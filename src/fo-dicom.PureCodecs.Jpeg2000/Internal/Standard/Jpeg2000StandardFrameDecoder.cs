using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using FellowOakDicom.Imaging;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal enum Jpeg2000DecodeProfile
    {
        ClassicOpenJpeg,
        HighThroughputOpenJph
    }

    internal sealed class Jpeg2000StandardFrameDecoder
    {
        private readonly Jpeg2000DecodeProfile _profile;

        public Jpeg2000StandardFrameDecoder()
            : this(Jpeg2000DecodeProfile.ClassicOpenJpeg)
        {
        }

        public Jpeg2000StandardFrameDecoder(Jpeg2000DecodeProfile profile)
        {
            _profile = profile;
        }

        public byte[] Decode(DicomPixelData targetPixelData, Jpeg2000SizeSegment siz, Jpeg2000CodingStyleDefault cod, Jpeg2000QuantizationDefault qcd, byte[] tileData)
        {
            return Decode(
                targetPixelData,
                siz,
                cod,
                qcd,
                ResolveDefaultCodingStyles(siz, cod),
                ResolveDefaultQuantizations(siz, qcd),
                tileData);
        }

        public byte[] Decode(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            byte[] tileData)
        {
            return Decode(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                Array.Empty<Jpeg2000ProgressionOrderChange>(),
                tileData);
        }

        public byte[] Decode(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<Jpeg2000ProgressionOrderChange> progressionChanges,
            byte[] tileData)
        {
            return Decode(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                new int[siz.Components.Count],
                progressionChanges,
                tileData);
        }

        public byte[] Decode(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<int> regionOfInterestShifts,
            IReadOnlyList<Jpeg2000ProgressionOrderChange> progressionChanges,
            byte[] tileData)
        {
            return Decode(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                regionOfInterestShifts,
                progressionChanges,
                null,
                tileData);
        }

        public byte[] Decode(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<int> regionOfInterestShifts,
            IReadOnlyList<Jpeg2000ProgressionOrderChange> progressionChanges,
            byte[]? packedPacketHeaders,
            byte[] tileData)
        {
            var image = Jpeg2000ImageModel.FromSizeSegment(siz);
            if (image.Tiles.Count != 1)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 multi-tile codestream requires tile-indexed decoding.");
            }

            return DecodeTile(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                regionOfInterestShifts,
                progressionChanges,
                packedPacketHeaders,
                tileData,
                image.Tiles[0]);
        }

        public byte[] DecodeTile(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            byte[] tileData,
            Jpeg2000TileModel tile)
        {
            return DecodeTile(
                targetPixelData,
                siz,
                cod,
                qcd,
                ResolveDefaultCodingStyles(siz, cod),
                ResolveDefaultQuantizations(siz, qcd),
                tileData,
                tile);
        }

        public byte[] DecodeTile(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            byte[] tileData,
            Jpeg2000TileModel tile)
        {
            return DecodeTile(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                Array.Empty<Jpeg2000ProgressionOrderChange>(),
                tileData,
                tile);
        }

        public byte[] DecodeTile(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<Jpeg2000ProgressionOrderChange> progressionChanges,
            byte[] tileData,
            Jpeg2000TileModel tile)
        {
            return DecodeTile(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                new int[siz.Components.Count],
                progressionChanges,
                tileData,
                tile);
        }

        public byte[] DecodeTile(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<int> regionOfInterestShifts,
            IReadOnlyList<Jpeg2000ProgressionOrderChange> progressionChanges,
            byte[] tileData,
            Jpeg2000TileModel tile)
        {
            return DecodeTile(
                targetPixelData,
                siz,
                cod,
                qcd,
                componentCodingStyles,
                componentQuantizations,
                regionOfInterestShifts,
                progressionChanges,
                null,
                tileData,
                tile);
        }

        public byte[] DecodeTile(
            DicomPixelData targetPixelData,
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod,
            Jpeg2000QuantizationDefault qcd,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<int> regionOfInterestShifts,
            IReadOnlyList<Jpeg2000ProgressionOrderChange> progressionChanges,
            byte[]? packedPacketHeaders,
            byte[] tileData,
            Jpeg2000TileModel tile)
        {
            Validate(targetPixelData, siz, cod);
            ValidateComponentParameters(siz, componentCodingStyles, componentQuantizations);
            if (regionOfInterestShifts == null || regionOfInterestShifts.Count != siz.Components.Count)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 resolved RGN component count does not match SIZ.");
            }

            var reusePlanes = _profile == Jpeg2000DecodeProfile.HighThroughputOpenJph;
            var components = CreateTileComponents(siz, componentCodingStyles, tile, reusePlanes);
            var resolutionCount = 0;
            for (var component = 0; component < componentCodingStyles.Count; component++)
            {
                resolutionCount = Math.Max(
                    resolutionCount,
                    componentCodingStyles[component].DecompositionLevels + 1);
            }

            var packetDecoder = new Jpeg2000StandardPacketDecoder(
                tileData,
                components.Length,
                cod.LayerCount,
                resolutionCount,
                cod.ProgressionOrder,
                components,
                cod.CodeBlockWidth,
                cod.CodeBlockHeight,
                cod.CodeBlockStyle,
                cod,
                componentCodingStyles,
                progressionChanges,
                packedPacketHeaders);
            packetDecoder.Decode();

            if (!reusePlanes)
            {
                return DecodeAndPack(targetPixelData, cod, componentCodingStyles, componentQuantizations,
                    regionOfInterestShifts, components);
            }

            try
            {
                for (var channel = 0; channel < components.Length; channel++)
                {
                    var plane = components[channel];
                    var count = checked(plane.Width * plane.Height);
                    // Empty subbands and omitted code-blocks reconstruct as zero.
                    if (componentCodingStyles[channel].Transformation == 0)
                    {
                        plane.FloatSamples = ArrayPool<float>.Shared.Rent(count);
                        Array.Clear(plane.FloatSamples, 0, count);
                    }
                    else
                    {
                        plane.Coefficients = ArrayPool<int>.Shared.Rent(count);
                        Array.Clear(plane.Coefficients, 0, count);
                    }
                }

                return DecodeAndPack(targetPixelData, cod, componentCodingStyles, componentQuantizations,
                    regionOfInterestShifts, components);
            }
            finally
            {
                foreach (var plane in components)
                {
                    if (plane.Coefficients.Length != 0) { ArrayPool<int>.Shared.Return(plane.Coefficients); }
                    if (plane.FloatSamples != null) { ArrayPool<float>.Shared.Return(plane.FloatSamples); }
                }
            }
        }

        private byte[] DecodeAndPack(
            DicomPixelData targetPixelData,
            Jpeg2000CodingStyleDefault cod,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> componentQuantizations,
            IReadOnlyList<int> regionOfInterestShifts,
            Jpeg2000StandardComponent[] components)
        {
            for (var channel = 0; channel < components.Length; channel++)
            {
                DecodeComponent(components[channel], componentCodingStyles[channel],
                    componentQuantizations[channel], regionOfInterestShifts[channel]);
            }

            if (cod.UsesMultipleComponentTransform && components.Length == 3)
            {
                var transform = componentCodingStyles[0].Transformation;
                if (componentCodingStyles[1].Transformation != transform
                    || componentCodingStyles[2].Transformation != transform)
                {
                    throw Jpeg2000Binary.CreateException(
                        "JPEG 2000 multiple component transform requires matching component transformations.");
                }

                if (transform == 0)
                {
                    if (targetPixelData.BitsAllocated == 8
                        && components[0].Precision == 8 && !components[0].IsSigned)
                    {
                        return _profile == Jpeg2000DecodeProfile.HighThroughputOpenJph
                            ? PackUnsignedRgb8Ict(components) : PackClassicUnsignedRgb8Ict(components);
                    }
                    ApplyInverseIct(components);
                }
                else if (targetPixelData.BitsAllocated == 8
                    && components[0].Precision == 8 && !components[0].IsSigned
                    && (_profile == Jpeg2000DecodeProfile.HighThroughputOpenJph
                        || (components[1].Precision == 8 && !components[1].IsSigned
                            && components[2].Precision == 8 && !components[2].IsSigned)))
                {
                    return PackUnsignedRgb8Rct(components);
                }
                else
                {
                    ApplyInverseRct(components);
                }
            }


            return Pack(targetPixelData, components);
        }

        private static void DecodeComponent(
            Jpeg2000StandardComponent component,
            Jpeg2000ResolvedCodingStyle cod,
            Jpeg2000ResolvedQuantization qcd,
            int regionOfInterestShift)
        {
            var blocks = component.AllCodeBlocks();
            var isHt = IsHighThroughput(cod);
            var sampleCount = component.Width * component.Height;
            Jpeg2000StandardTier1Decoder? decoder = null;
            int[]? htCoefficients = null;
            if (cod.Transformation == 0)
            {
                component.FloatSamples ??= new float[sampleCount];
            }

            foreach (var block in blocks)
            {
                if (block.DataLength == 0 || block.TotalPasses == 0)
                {
                    continue;
                }

                if (isHt)
                {
                    DecodeHighThroughputBlock(component, cod, qcd, block, ref htCoefficients);
                    continue;
                }

                var coefficients = DecodeStandardBlock(component, cod, qcd, block, regionOfInterestShift, ref decoder);
                if (component.FloatSamples != null)
                {
                    DequantizeBlock(component, cod, qcd, block, coefficients, component.FloatSamples);
                    continue;
                }

                var plane = component.Coefficients;
                var componentWidth = component.Width;
                var destination = block.Y0 * componentWidth + block.X0;
                for (var y = 0; y < block.Height; y++, destination += componentWidth)
                {
                    var source = y * block.Width;
                    if (regionOfInterestShift != 0)
                    {
                        Array.Copy(coefficients, source, plane, destination, block.Width);
                        continue;
                    }

                    // Remove Tier-1 fractional bits while storing the block in the tile plane.
                    for (var x = 0; x < block.Width; x++)
                    {
                        plane[destination + x] = Jpeg2000StandardTier1Decoder.TruncateCoefficient(coefficients[source + x]);
                    }
                }
            }

            if (cod.Transformation == 1)
            {
                var samples = component.Coefficients;
                if (IsHighThroughput(cod))
                {
                    Jpeg2000StandardWavelet.Inverse53HighThroughput(samples, component.Width, component.Height, component.Levels, component.X0, component.Y0);
                }
                else
                {
                    Jpeg2000StandardWavelet.Inverse53Classic(samples, component.Width, component.Height, component.Levels, component.X0, component.Y0);
                }
                component.Samples = samples;
                return;
            }

            if (cod.Transformation == 0)
            {
                Jpeg2000StandardIrreversibleWavelet.Inverse97InPlace(component.FloatSamples!, component.Width,
                    component.Height, component.Levels, useOpenJphNormalization: isHt);
                return;
            }

            throw Jpeg2000Binary.CreateException("JPEG 2000 transformation type is unsupported.");
        }

        private static int[] DecodeStandardBlock(
            Jpeg2000StandardComponent component,
            Jpeg2000ResolvedCodingStyle cod,
            Jpeg2000ResolvedQuantization qcd,
            Jpeg2000StandardCodeBlock block,
            int regionOfInterestShift,
            ref Jpeg2000StandardTier1Decoder? decoder)
        {
            var bitPlaneCount = EstimateBitPlaneCount(component, cod, qcd, block);
            if (decoder == null)
            {
                decoder = new Jpeg2000StandardTier1Decoder(block.Width, block.Height, block.Orientation, cod.CodeBlockStyle);
            }
            else
            {
                decoder.ResetBlock(block.Width, block.Height, block.Orientation);
            }

            return cod.Transformation == 0 || regionOfInterestShift == 0
                ? decoder.DecodeScaled(block.Data, block.TotalPasses, bitPlaneCount, regionOfInterestShift)
                : decoder.Decode(block.Data, block.TotalPasses, bitPlaneCount, regionOfInterestShift);
        }

        private static void DecodeHighThroughputBlock(
            Jpeg2000StandardComponent component,
            Jpeg2000ResolvedCodingStyle cod,
            Jpeg2000ResolvedQuantization qcd,
            Jpeg2000StandardCodeBlock block,
            ref int[]? coefficientBuffer)
        {
            var reversible = cod.Transformation == 1 && qcd.Style == Jpeg2000QuantizationStyle.None;
            var irreversible = cod.Transformation == 0 && qcd.Style == Jpeg2000QuantizationStyle.ScalarExpounded;
            if (!reversible && !irreversible)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K pure decoder supports reversible lossless and scalar-expounded irreversible cleanup code-blocks.");
            }

            if (block.TotalPasses > 3)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K pure decoder currently supports up to three HT coding passes.");
            }

            int[] coefficients;
            try
            {
                // Wider refills help the short magnitude fields in 8-bit frames.
                coefficients = DecodeHighThroughputCoefficients(block, coefficientBuffer, component.Precision <= 8);
                coefficientBuffer = coefficients;
            }
            catch (FellowOakDicom.Imaging.Codec.DicomCodecException ex)
            {
                throw Jpeg2000Binary.CreateException(
                    $"HTJ2K code-block decode failed at x={block.X0}, y={block.Y0}, local=({block.LocalX},{block.LocalY}), orientation={block.Orientation}, zeroBitPlanes={block.ZeroBitPlanes}, size={block.Width}x{block.Height}, passes={block.TotalPasses}, segments={DescribeSegments(block)}. {ex.Message}");
            }

            // Keep the coordinate-based lookup for tiles whose subband origin is offset.
            var resolution = component.X0 == 0 && component.Y0 == 0 ? block.Resolution
                : ResolutionForBlock(cod.DecompositionLevels, block.Orientation, block.X0, block.Y0, component.Width, component.Height);
            var index = SubbandIndex(cod.DecompositionLevels, resolution, block.Orientation);
            var kMax = EstimateHighThroughputBandKmax(component, cod, qcd, block, index);
            if (reversible)
            {
                StoreOpenJphReversibleCodeBlock(coefficients, component, block, kMax);
                return;
            }

            UnscaleOpenJphIrreversibleCodeBlock(component, qcd, block, coefficients, kMax, index);
        }

        private static int[] DecodeHighThroughputCoefficients(Jpeg2000StandardCodeBlock block, int[]? coefficientBuffer,
            bool preferWideRefill)
        {
            var cleanup = block.Segments.Count == 0 ? new ArraySegment<byte>(block.Data) : block.Segments[0].Slice;
            if (block.Segments.Count == 0 || block.TotalPasses <= 1)
            {
                return Jpeg2000HtStandardCleanupPassDecoder.DecodeSegment(cleanup, Array.Empty<byte>(),
                    passCount: 1, block.Width, block.Height, block.ZeroBitPlanes, coefficientBuffer, preferWideRefill);
            }

            var refinementLength = 0;
            for (var i = 1; i < block.Segments.Count; i++)
            {
                refinementLength += block.Segments[i].Slice.Count;
            }

            var refinement = new byte[refinementLength];
            var offset = 0;
            for (var i = 1; i < block.Segments.Count; i++)
            {
                var data = block.Segments[i].Slice;
                data.AsSpan().CopyTo(refinement.AsSpan(offset));
                offset += data.Count;
            }

            return Jpeg2000HtStandardCleanupPassDecoder.DecodeSegment(
                cleanup,
                refinement,
                block.TotalPasses,
                block.Width,
                block.Height,
                block.ZeroBitPlanes,
                coefficientBuffer);
        }

        private static string DescribeSegments(Jpeg2000StandardCodeBlock block)
        {
            if (block.Segments.Count == 0)
            {
                return block.Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            var values = new string[block.Segments.Count];
            for (var i = 0; i < values.Length; i++)
            {
                var data = block.Segments[i].Slice.AsSpan();
                values[i] = data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (data.Length >= 2)
                {
                    values[i] += ":" + data[data.Length - 2].ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + data[data.Length - 1].ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            return string.Join(",", values);
        }

        private static int EstimateHighThroughputBandKmax(
            Jpeg2000StandardComponent component,
            Jpeg2000ResolvedCodingStyle cod,
            Jpeg2000ResolvedQuantization qcd,
            Jpeg2000StandardCodeBlock block, int index)
        {
            if (index >= 0 && index < qcd.StepSizes.Count)
            {
                if (qcd.Style == Jpeg2000QuantizationStyle.None)
                {
                    return (qcd.StepSizes[index] >> 3) + qcd.GuardBits - 1;
                }

                if (qcd.Style == Jpeg2000QuantizationStyle.ScalarExpounded)
                {
                    return Jpeg2000HtIrreversibleQuantization.Kmax(qcd.StepSizes[index], qcd.GuardBits);
                }
            }

            return EstimateBandBitPlaneDepth(component, cod, qcd, block);
        }

        private static void StoreOpenJphReversibleCodeBlock(int[] coefficients, Jpeg2000StandardComponent component,
            Jpeg2000StandardCodeBlock block, int kMax)
        {
            var shift = 31 - kMax;
            var vectorize = shift >= 7 && shift < 31 && Vector.IsHardwareAccelerated;
            // Mask discarded bits first: the surviving 24 bits fit exactly in a float.
            var mask = new Vector<int>(int.MaxValue & (-1 << shift));
            var scale = new Vector<float>(1.0f / (1 << shift));
            var destination = component.Coefficients;
            var target = block.Y0 * component.Width + block.X0;
            var source = 0;
            for (var y = 0; y < block.Height; y++, target += component.Width)
            {
                var x = 0;
                if (vectorize)
                {
                    for (; x <= block.Width - Vector<int>.Count; x += Vector<int>.Count, source += Vector<int>.Count)
                    {
                        var values = new Vector<int>(coefficients, source);
                        var signs = Vector.LessThan(values, Vector<int>.Zero);
                        var magnitudes = Vector.ConvertToInt32(Vector.ConvertToSingle(values & mask) * scale);
                        ((magnitudes ^ signs) - signs).CopyTo(destination, target + x);
                    }
                }

                for (; x < block.Width; x++, source++)
                {
                    var value = coefficients[source];
                    var magnitude = (value & int.MaxValue) >> shift;
                    var sign = value >> 31;
                    destination[target + x] = (magnitude ^ sign) - sign;
                }
            }
        }

        private static void UnscaleOpenJphIrreversibleCodeBlock(
            Jpeg2000StandardComponent component,
            Jpeg2000ResolvedQuantization qcd,
            Jpeg2000StandardCodeBlock block,
            int[] coefficients,
            int kMax, int index)
        {
            if (qcd.StepSizes.Count == 0)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K irreversible QCD marker does not contain quantization steps.");
            }

            if (index < 0 || index >= qcd.StepSizes.Count)
            {
                index = qcd.StepSizes.Count - 1;
            }

            var delta = Jpeg2000HtIrreversibleQuantization.DecodeDelta(qcd.StepSizes[index], block.Orientation, kMax)
                * Math.Pow(2.0, component.Precision);
            Jpeg2000HtIrreversibleQuantization.FromSignMagnitude(coefficients, (float)delta,
                component.FloatSamples!, block.Y0 * component.Width + block.X0,
                component.Width, block.Width, block.Height);
        }

        private static bool IsHighThroughput(Jpeg2000ResolvedCodingStyle cod)
        {
            return (cod.CodeBlockStyle & 0x40) != 0;
        }

        private static void DequantizeBlock(Jpeg2000StandardComponent component, Jpeg2000ResolvedCodingStyle cod,
            Jpeg2000ResolvedQuantization qcd, Jpeg2000StandardCodeBlock block, int[] coefficients, float[] samples)
        {
            var resolution = ResolutionForBlock(cod.DecompositionLevels, block.Orientation, block.X0, block.Y0, component.Width, component.Height);
            var index = SubbandIndex(cod.DecompositionLevels, resolution, block.Orientation);
            var step = 1.0;
            if (index >= 0 && index < qcd.StepSizes.Count)
            {
                step = Jpeg2000QuantizationTable.DecodeStepSize(qcd.StepSizes[index], component.Precision);
            }
            if (qcd.Style != Jpeg2000QuantizationStyle.None) { step /= 64.0; }

            var source = 0;
            var start = block.Y0 * component.Width + block.X0;
            for (var row = 0; row < block.Height; row++, start += component.Width)
            {
                for (var x = 0; x < block.Width; x++)
                {
                    samples[start + x] = (float)(coefficients[source++] * step);
                }
            }
        }


        private static int EstimateBitPlaneCount(Jpeg2000StandardComponent component, Jpeg2000ResolvedCodingStyle cod, Jpeg2000ResolvedQuantization qcd, Jpeg2000StandardCodeBlock block)
        {
            var zeroBitPlanes = block.ZeroBitPlanes;
            var subbandBits = EstimateBandBitPlaneDepth(component, cod, qcd, block);
            var codeBlockBits = subbandBits - zeroBitPlanes;
            if (codeBlockBits <= 0)
            {
                return -1;
            }

            return codeBlockBits;
        }

        private static int EstimateBandBitPlaneDepth(Jpeg2000StandardComponent component, Jpeg2000ResolvedCodingStyle cod, Jpeg2000ResolvedQuantization qcd, Jpeg2000StandardCodeBlock block)
        {
            if (qcd.Style != Jpeg2000QuantizationStyle.None)
            {
                var resolution = ResolutionForBlock(cod.DecompositionLevels, block.Orientation, block.X0, block.Y0, component.Width, component.Height);
                var index = SubbandIndex(cod.DecompositionLevels, resolution, block.Orientation);
                if (index >= 0 && index < qcd.StepSizes.Count)
                {
                    return Jpeg2000QuantizationTable.BitPlaneDepth(qcd.StepSizes[index], qcd.GuardBits);
                }
            }

            return component.Precision + GainBits(block.Orientation) + qcd.GuardBits - 1;
        }

        private static int SubbandIndex(int levels, int resolution, int orientation)
        {
            if (resolution < 0 || resolution > levels)
            {
                return -1;
            }

            if (resolution == 0)
            {
                return orientation == 0 ? 0 : -1;
            }

            if (orientation < 1 || orientation > 3)
            {
                return -1;
            }

            return 1 + ((resolution - 1) * 3) + (orientation - 1);
        }

        private static int ResolutionForBlock(int levels, int orientation, int x0, int y0, int width, int height)
        {
            if (orientation == 0)
            {
                return 0;
            }

            for (var resolution = 1; resolution <= levels; resolution++)
            {
                var bands = Jpeg2000StandardGeometry.GetSubbands(width, height, 0, 0, levels, resolution);
                foreach (var band in bands)
                {
                    if (band.Orientation == orientation
                        && x0 >= band.OffsetX
                        && y0 >= band.OffsetY
                        && x0 < band.OffsetX + band.Width
                        && y0 < band.OffsetY + band.Height)
                    {
                        return resolution;
                    }
                }
            }

            return -1;
        }

        private static int GainBits(int orientation)
        {
            return orientation == 3 ? 2 : orientation == 0 ? 0 : 1;
        }

        private static Jpeg2000StandardComponent[] CreateComponents(
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod)
        {
            return CreateTileComponents(
                siz,
                ResolveDefaultCodingStyles(siz, cod),
                Jpeg2000ImageModel.FromSizeSegment(siz).Tiles[0]);
        }

        private static Jpeg2000StandardComponent[] CreateTileComponents(
            Jpeg2000SizeSegment siz,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> componentCodingStyles,
            Jpeg2000TileModel tile, bool deferCoefficients = false)
        {
            var components = new Jpeg2000StandardComponent[siz.Components.Count];
            var tileX0 = checked((int)tile.X0);
            var tileY0 = checked((int)tile.Y0);
            var tileX1 = checked((int)tile.X1);
            var tileY1 = checked((int)tile.Y1);

            for (var i = 0; i < components.Length; i++)
            {
                var source = siz.Components[i];
                if (source.HorizontalSeparation != 1 || source.VerticalSeparation != 1)
                {
                    throw Jpeg2000Binary.CreateException("JPEG 2000 component subsampling is not supported by the standard decoder yet.");
                }

                components[i] = new Jpeg2000StandardComponent(
                    i,
                    tileX0,
                    tileY0,
                    tileX1 - tileX0,
                    tileY1 - tileY0,
                    componentCodingStyles[i].DecompositionLevels,
                    source.Precision,
                    source.IsSigned,
                    allocateCoefficients: !deferCoefficients && componentCodingStyles[i].Transformation != 0);
            }

            return components;
        }

        private static Jpeg2000ResolvedCodingStyle[] ResolveDefaultCodingStyles(
            Jpeg2000SizeSegment siz,
            Jpeg2000CodingStyleDefault cod)
        {
            var styles = new Jpeg2000ResolvedCodingStyle[siz.Components.Count];
            for (var component = 0; component < styles.Length; component++)
            {
                styles[component] = Jpeg2000ResolvedCodingStyle.FromDefault(component, cod);
            }

            return styles;
        }

        private static Jpeg2000ResolvedQuantization[] ResolveDefaultQuantizations(
            Jpeg2000SizeSegment siz,
            Jpeg2000QuantizationDefault qcd)
        {
            var quantizations = new Jpeg2000ResolvedQuantization[siz.Components.Count];
            for (var component = 0; component < quantizations.Length; component++)
            {
                quantizations[component] = Jpeg2000ResolvedQuantization.FromDefault(component, qcd);
            }

            return quantizations;
        }

        private static void ValidateComponentParameters(
            Jpeg2000SizeSegment siz,
            IReadOnlyList<Jpeg2000ResolvedCodingStyle> codingStyles,
            IReadOnlyList<Jpeg2000ResolvedQuantization> quantizations)
        {
            if (codingStyles.Count != siz.Components.Count || quantizations.Count != siz.Components.Count)
            {
                throw Jpeg2000Binary.CreateException(
                    "JPEG 2000 component marker state does not match the SIZ component count.");
            }

            for (var component = 0; component < siz.Components.Count; component++)
            {
                if (codingStyles[component].ComponentIndex != component
                    || quantizations[component].ComponentIndex != component)
                {
                    throw Jpeg2000Binary.CreateException(
                        "JPEG 2000 component marker state is out of order.");
                }
            }
        }


        private static byte[] PackUnsignedRgb8Rct(Jpeg2000StandardComponent[] components)
        {
            var luma = components[0].Samples;
            var cb = components[1].Samples;
            var cr = components[2].Samples;
            var count = components[0].Width * components[0].Height;
            var result = new byte[count * 3];
            for (var i = 0; i < count; i++)
            {
                var blueDifference = cb[i];
                var redDifference = cr[i];
                var green = luma[i] - ((blueDifference + redDifference) >> 2) + 128;
                result[3 * i] = (byte)Math.Min(Math.Max(green + redDifference, 0), 255);
                result[3 * i + 1] = (byte)Math.Min(Math.Max(green, 0), 255);
                result[3 * i + 2] = (byte)Math.Min(Math.Max(green + blueDifference, 0), 255);
            }

            return result;
        }

        private static byte[] PackUnsignedRgb8Ict(Jpeg2000StandardComponent[] components)
        {
            var luma = components[0].FloatSamples!;
            var cb = components[1].FloatSamples!;
            var cr = components[2].FloatSamples!;
            var sampleCount = checked(components[0].Width * components[0].Height);
            var pixels = new byte[checked(sampleCount * 3)];
            var i = Vector.IsHardwareAccelerated
                ? PackUnsignedRgb8IctVectors(luma, cb, cr, sampleCount, pixels, highThroughput: true)
                : 0;
            for (; i < sampleCount; i++)
            {
                var y = luma[i];
                var u = cb[i];
                var v = cr[i];
                var offset = i * 3;
                pixels[offset] = ToByte(y + 1.402f * v);
                pixels[offset + 1] = ToByte((y - 0.7141363f * v) - 0.3441363f * u);
                pixels[offset + 2] = ToByte(y + 1.772f * u);
            }

            return pixels;

            static byte ToByte(float sample) => (byte)Math.Min(Math.Max(0, (int)Math.Round(sample) + 128), 255);
        }

        // Keep the profile-specific arithmetic outside the existing HT packing loop.
        private static byte[] PackClassicUnsignedRgb8Ict(Jpeg2000StandardComponent[] components)
        {
            var luma = components[0].FloatSamples!;
            var cb = components[1].FloatSamples!;
            var cr = components[2].FloatSamples!;
            var sampleCount = checked(components[0].Width * components[0].Height);
            var pixels = new byte[checked(sampleCount * 3)];
            var i = Vector.IsHardwareAccelerated
                ? PackUnsignedRgb8IctVectors(luma, cb, cr, sampleCount, pixels, highThroughput: false)
                : 0;
            for (; i < sampleCount; i++)
            {
                var y = luma[i];
                var u = cb[i];
                var v = cr[i];
                var offset = i * 3;
                pixels[offset] = ToByte(y + 1.402f * v);
                pixels[offset + 1] = ToByte((y - 0.34413f * u) - 0.71414f * v);
                pixels[offset + 2] = ToByte(y + 1.772f * u);
            }

            return pixels;

            static byte ToByte(float sample) => (byte)Math.Min(Math.Max(0, (int)Math.Round(sample) + 128), 255);
        }

        private static int PackUnsignedRgb8IctVectors(
            float[] luma, float[] cb, float[] cr, int sampleCount, byte[] pixels, bool highThroughput)
        {
            var redScale = new Vector<float>(1.402f);
            var greenCbScale = new Vector<float>(highThroughput ? 0.3441363f : 0.34413f);
            var greenCrScale = new Vector<float>(highThroughput ? 0.7141363f : 0.71414f);
            var blueScale = new Vector<float>(1.772f);
            var integralLimit = new Vector<float>(8388608f);
            var bias = new Vector<int>(128);
            var maximum = new Vector<int>(255);
            var lanes = Vector<int>.Count;
            Span<Vector<int>> rgb = stackalloc Vector<int>[3];
            var channels = MemoryMarshal.Cast<Vector<int>, int>(rgb);
            var pixel = 0;
            var destination = 0;
            for (; pixel <= sampleCount - lanes; pixel += lanes)
            {
                var y = new Vector<float>(luma, pixel);
                var u = new Vector<float>(cb, pixel);
                var v = new Vector<float>(cr, pixel);
                var red = y + redScale * v;
                var green = highThroughput
                    ? (y - greenCrScale * v) - greenCbScale * u
                    : (y - greenCbScale * u) - greenCrScale * v;
                var blue = y + blueScale * u;
                if (!Vector.LessThanAll(Vector.Abs(red), integralLimit)
                    || !Vector.LessThanAll(Vector.Abs(green), integralLimit)
                    || !Vector.LessThanAll(Vector.Abs(blue), integralLimit))
                {
                    break;
                }

                rgb[0] = RoundAndClip(red);
                rgb[1] = RoundAndClip(green);
                rgb[2] = RoundAndClip(blue);
                for (var lane = 0; lane < lanes; lane++, destination += 3)
                {
                    pixels[destination] = (byte)channels[lane];
                    pixels[destination + 1] = (byte)channels[lanes + lane];
                    pixels[destination + 2] = (byte)channels[2 * lanes + lane];
                }
            }

            return pixel;

            Vector<int> RoundAndClip(Vector<float> value)
            {
                // Adding signed 2^23 rounds values in the guarded range to nearest even.
                var offset = Vector.ConditionalSelect(Vector.LessThan(value, Vector<float>.Zero), -integralLimit, integralLimit);
                var rounded = Vector.ConvertToInt32((value + offset) - offset) + bias;
                return Vector.Min(Vector.Max(Vector<int>.Zero, rounded), maximum);
            }
        }

        private static void ApplyInverseRct(Jpeg2000StandardComponent[] components)
        {
            var count = components[0].Width * components[0].Height;
            for (var i = 0; i < count; i++)
            {
                var y = components[0].Samples[i];
                var cb = components[1].Samples[i];
                var cr = components[2].Samples[i];
                var g = y - ((cb + cr) >> 2);
                var r = cr + g;
                var b = cb + g;
                components[0].Samples[i] = r;
                components[1].Samples[i] = g;
                components[2].Samples[i] = b;
            }
        }

        private void ApplyInverseIct(Jpeg2000StandardComponent[] components)
        {
            var red = components[0].FloatSamples!;
            var green = components[1].FloatSamples!;
            var blue = components[2].FloatSamples!;
            var ht = _profile == Jpeg2000DecodeProfile.HighThroughputOpenJph;
            var count = components[0].Width * components[0].Height;
            for (var i = 0; i < count; i++)
            {
                var y = red[i];
                var cb = green[i];
                var cr = blue[i];
                red[i] = y + 1.402f * cr;
                green[i] = ht ? (y - 0.7141363f * cr) - 0.3441363f * cb
                    : (y - 0.34413f * cb) - 0.71414f * cr;
                blue[i] = y + 1.772f * cb;
            }
        }

        private byte[] Pack(DicomPixelData targetPixelData, Jpeg2000StandardComponent[] components)
        {
            var bytesPerSample = targetPixelData.BitsAllocated / 8;
            var pixelCount = components[0].Width * components[0].Height;
            var result = new byte[pixelCount * components.Length * bytesPerSample];
            var max = (1 << components[0].Precision) - 1;
            var stride = components.Length * bytesPerSample;
            for (var channel = 0; channel < components.Length; channel++)
            {
                var component = components[channel];
                var half = 1 << (component.Precision - 1);
                var bias = component.IsSigned ? 0 : half;
                var min = component.IsSigned ? -half : 0;
                var upper = component.IsSigned ? half - 1 : max;
                var integerSamples = component.Samples;
                var floatSamples = component.FloatSamples;
                var pixel = 0;
                if (components.Length == 1 && floatSamples == null
                    && Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
                {
                    pixel = PackIntegerVectors(integerSamples, result, bytesPerSample, pixelCount, bias, min, upper, max);
                }
                else if (components.Length == 1 && floatSamples != null && (bytesPerSample == 1 || bytesPerSample == 2)
                    && Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
                {
                    pixel = PackFloatSamples(floatSamples, result, bytesPerSample, pixelCount, bias, min, upper, max);
                }

                var offset = pixel * stride + channel * bytesPerSample;
                for (; pixel < pixelCount; pixel++, offset += stride)
                {
                    var value = floatSamples != null ? (int)Math.Round(floatSamples[pixel]) : integerSamples[pixel];
                    value += bias;
                    value = Math.Min(Math.Max(min, value), upper) & max;
                    result[offset] = (byte)value;
                    if (bytesPerSample == 2)
                    {
                        result[offset + 1] = (byte)(value >> 8);
                    }
                }
            }

            return result;
        }

        private static int PackFloatSamples(float[] samples, byte[] result, int bytesPerSample, int count, int bias, int min, int max, int mask)
        {
            var biasVector = new Vector<int>(bias);
            var minimum = new Vector<int>(min);
            var maximum = new Vector<int>(max);
            var storedMask = new Vector<int>(mask);
            var integralLimit = new Vector<float>(8388608f);
            var pixel = 0;
            for (; pixel <= count - Vector<ushort>.Count; pixel += Vector<ushort>.Count)
            {
                var first = new Vector<float>(samples, pixel);
                var second = new Vector<float>(samples, pixel + Vector<int>.Count);
                if (!Vector.LessThanAll(Vector.Abs(first), integralLimit)
                    || !Vector.LessThanAll(Vector.Abs(second), integralLimit)) { break; }

                var words = Vector.Narrow(RoundSample(first), RoundSample(second));
                if (bytesPerSample == 2)
                {
                    Vector.AsVectorByte(words).CopyTo(result, pixel * 2);
                }
                else
                {
                    var packed = Vector.Narrow(words, Vector<ushort>.Zero);
                    var chunks = Vector.AsVectorUInt64(packed);
                    for (var i = 0; i < Vector<ulong>.Count / 2; i++)
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(pixel + 8 * i), chunks[i]);
                    }
                }
            }
            return pixel;

            Vector<uint> RoundSample(Vector<float> value)
            {
                // Within this range, adding signed 2^23 rounds to nearest even.
                var offset = Vector.ConditionalSelect(Vector.LessThan(value, Vector<float>.Zero), -integralLimit, integralLimit);
                var rounded = Vector.ConvertToInt32((value + offset) - offset) + biasVector;
                return Vector.AsVectorUInt32(Vector.Min(Vector.Max(minimum, rounded), maximum) & storedMask);
            }
        }

        private static int PackIntegerVectors(int[] samples, byte[] result, int bytesPerSample, int count, int bias, int min, int max, int mask)
        {
            var biasVector = new Vector<int>(bias);
            var minVector = new Vector<int>(min);
            var maxVector = new Vector<int>(max);
            var maskVector = new Vector<int>(mask);
            var pixel = 0;
            if (bytesPerSample == 2)
            {
                for (; pixel <= count - Vector<ushort>.Count; pixel += Vector<ushort>.Count)
                {
                    Vector.AsVectorByte(PackWords(pixel)).CopyTo(result, pixel * 2);
                }
            }
            else if (bytesPerSample == 1)
            {
                for (; pixel <= count - Vector<byte>.Count; pixel += Vector<byte>.Count)
                {
                    Vector.Narrow(PackWords(pixel), PackWords(pixel + Vector<ushort>.Count)).CopyTo(result, pixel);
                }
            }

            return pixel;

            Vector<ushort> PackWords(int index)
            {
                var low = new Vector<int>(samples, index) + biasVector;
                var high = new Vector<int>(samples, index + Vector<int>.Count) + biasVector;
                low = Vector.Min(Vector.Max(minVector, low), maxVector) & maskVector;
                high = Vector.Min(Vector.Max(minVector, high), maxVector) & maskVector;
                return Vector.Narrow(Vector.AsVectorUInt32(low), Vector.AsVectorUInt32(high));
            }
        }

        private void Validate(DicomPixelData targetPixelData, Jpeg2000SizeSegment siz, Jpeg2000CodingStyleDefault cod)
        {
            if (targetPixelData.Width != (int)(siz.ReferenceGridWidth - siz.ImageOffsetX)
                || targetPixelData.Height != (int)(siz.ReferenceGridHeight - siz.ImageOffsetY)
                || targetPixelData.SamplesPerPixel != siz.Components.Count)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 codestream dimensions conflict with DICOM pixel metadata.");
            }

            var targetIsSigned = targetPixelData.PixelRepresentation == PixelRepresentation.Signed;
            var allComponentsUseStoredPrecision = true;
            var allComponentsUseAllocatedPrecision = _profile == Jpeg2000DecodeProfile.HighThroughputOpenJph
                && targetPixelData.BitsStored < targetPixelData.BitsAllocated;
            for (var component = 0; component < siz.Components.Count; component++)
            {
                var sizeComponent = siz.Components[component];
                allComponentsUseStoredPrecision &= sizeComponent.Precision == targetPixelData.BitsStored;
                allComponentsUseAllocatedPrecision &= sizeComponent.Precision == targetPixelData.BitsAllocated;

                if (sizeComponent.IsSigned != targetIsSigned)
                {
                    throw Jpeg2000Binary.CreateException(
                        $"JPEG 2000 SIZ component {component} signedness conflicts with DICOM PixelRepresentation.");
                }
            }

            if (!allComponentsUseStoredPrecision && !allComponentsUseAllocatedPrecision)
            {
                throw Jpeg2000Binary.CreateException(
                    "JPEG 2000 SIZ component precision conflicts with DICOM pixel metadata.");
            }

            if (cod.LayerCount <= 0)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 layer count is invalid.");
            }
        }
    }
}

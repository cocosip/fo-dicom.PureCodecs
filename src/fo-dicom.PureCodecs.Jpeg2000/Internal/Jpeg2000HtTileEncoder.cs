using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using FellowOakDicom.Imaging;
using FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal
{
    internal sealed class Jpeg2000HtTileEncoder
    {
        private const int CodeBlockWidth = 64;
        private const int CodeBlockHeight = 64;

        public byte[] EncodeLossless(DicomPixelData pixelData, byte[] frame, Jpeg2000ProgressionOrder progressionOrder, int decompositionLevels)
        {
            return Concat(EncodeLosslessTileParts(pixelData, frame, progressionOrder, decompositionLevels, pixelData.BitsStored));
        }

        public byte[][] EncodeLosslessTileParts(DicomPixelData pixelData, byte[] frame, Jpeg2000ProgressionOrder progressionOrder, int decompositionLevels, int codingBitDepth)
        {
            if (pixelData.SamplesPerPixel != 1 && pixelData.SamplesPerPixel != 3)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K encoder currently supports monochrome and RGB frames only.");
            }

            var width = (int)pixelData.Width;
            var height = (int)pixelData.Height;
            var planes = new int[pixelData.SamplesPerPixel][];
            var encodedComponents = new List<List<List<Jpeg2000EncodedBlock>>>(planes.Length);
            var geometry = CreateBlockGeometry(pixelData, codingBitDepth, decompositionLevels);
            var exponents = Jpeg2000ReversibleBiboGains.CreateReversibleExponentBits(codingBitDepth, planes.Length == 3, decompositionLevels);
            var scaled = ArrayPool<int>.Shared.Rent(CodeBlockWidth * CodeBlockHeight);
            try
            {
                for (var i = 0; i < planes.Length; i++)
                {
                    planes[i] = ArrayPool<int>.Shared.Rent(checked(width * height));
                }
                ReadReversibleComponents(frame, planes, pixelData.BitsAllocated, codingBitDepth,
                    pixelData.PixelRepresentation == PixelRepresentation.Signed);
                foreach (var plane in planes)
                {
                    Jpeg2000StandardWavelet.Forward53InPlace(plane, width, height, decompositionLevels, 0, 0);
                    encodedComponents.Add(BuildHtCodeBlocksByResolution(plane, width, geometry, exponents, scaled));
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(scaled);
                foreach (var plane in planes)
                {
                    if (plane != null) { ArrayPool<int>.Shared.Return(plane); }
                }
            }

            return EncodePacketsByResolution(encodedComponents, progressionOrder, decompositionLevels);
        }

        public byte[] EncodeLossy(DicomPixelData pixelData, byte[] frame, Jpeg2000ProgressionOrder progressionOrder, int decompositionLevels, ushort[] encodedSteps)
        {
            return Concat(EncodeLossyTileParts(pixelData, frame, progressionOrder, decompositionLevels, encodedSteps, pixelData.BitsStored));
        }

        public byte[][] EncodeLossyTileParts(DicomPixelData pixelData, byte[] frame, Jpeg2000ProgressionOrder progressionOrder, int decompositionLevels, ushort[] encodedSteps, int codingBitDepth)
        {
            if (pixelData.SamplesPerPixel != 1 && pixelData.SamplesPerPixel != 3)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K encoder currently supports monochrome and RGB frames only.");
            }

            var width = (int)pixelData.Width;
            var height = (int)pixelData.Height;
            var planes = new float[pixelData.SamplesPerPixel][];
            var encodedComponents = new List<List<List<Jpeg2000EncodedBlock>>>(planes.Length);
            var geometry = CreateBlockGeometry(pixelData, codingBitDepth, decompositionLevels);
            var quantization = new (int MissingBits, int Threshold, float InverseDelta)[(3 * decompositionLevels) + 1];
            for (var i = 0; i < quantization.Length; i++)
            {
                var step = encodedSteps[Math.Min(i, encodedSteps.Length - 1)];
                var orientation = i == 0 ? 0 : ((i - 1) % 3) + 1;
                var kMax = Jpeg2000HtIrreversibleQuantization.Kmax(step, guardBits: 1);
                var delta = Jpeg2000HtIrreversibleQuantization.DecodeDelta(step, orientation, kMax);
                var missingBits = Math.Max(0, kMax - 1);
                quantization[i] = (missingBits, 1 << (30 - missingBits), delta > 0 ? 1.0f / (float)delta : 1.0f);
            }

            var scaled = ArrayPool<int>.Shared.Rent(CodeBlockWidth * CodeBlockHeight);
            try
            {
                for (var i = 0; i < planes.Length; i++)
                {
                    planes[i] = ArrayPool<float>.Shared.Rent(checked(width * height));
                }
                ReadIrreversibleComponents(frame, planes, pixelData.BitsAllocated, codingBitDepth,
                    pixelData.PixelRepresentation == PixelRepresentation.Signed);
                foreach (var plane in planes)
                {
                    Jpeg2000StandardIrreversibleWavelet.Forward97HighThroughputInPlace(plane, width, height, decompositionLevels);
                    encodedComponents.Add(BuildHtIrreversibleCodeBlocksByResolution(plane, width, geometry, quantization, scaled));
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(scaled);
                foreach (var plane in planes)
                {
                    if (plane != null) { ArrayPool<float>.Shared.Return(plane); }
                }
            }

            return EncodePacketsByResolution(encodedComponents, progressionOrder, decompositionLevels);
        }

        private static byte[] EncodePackets(IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components, Jpeg2000ProgressionOrder progressionOrder, int decompositionLevels)
        {
            return Concat(EncodePacketsByResolution(components, progressionOrder, decompositionLevels));
        }

        private static byte[][] EncodePacketsByResolution(IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components, Jpeg2000ProgressionOrder progressionOrder, int decompositionLevels)
        {
            var precinctBlocks = GroupBlocksByPrecinct(components);
            var bytesByResolution = new List<byte>[decompositionLevels + 1];
            for (var i = 0; i < bytesByResolution.Length; i++)
            {
                bytesByResolution[i] = new List<byte>();
            }

            foreach (var packet in EnumeratePackets(precinctBlocks, progressionOrder, decompositionLevels))
            {
                WriteHighThroughputPacket(
                    bytesByResolution[packet.ResolutionLevel],
                    precinctBlocks[packet.ComponentIndex][packet.ResolutionLevel][packet.PrecinctIndex]);
            }

            var result = new byte[bytesByResolution.Length][];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = bytesByResolution[i].ToArray();
            }

            return result;
        }

        private static byte[] Concat(IReadOnlyList<byte[]> parts)
        {
            var length = 0;
            foreach (var part in parts)
            {
                length += part.Length;
            }

            var result = new byte[length];
            var offset = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, result, offset, part.Length);
                offset += part.Length;
            }

            return result;
        }

        private static void WriteHighThroughputPacket(List<byte> output, IReadOnlyList<Jpeg2000EncodedBlock> blocks)
        {
            blocks = blocks ?? Array.Empty<Jpeg2000EncodedBlock>();
            var bands = SplitBands(blocks);
            var header = new Jpeg2000PacketBitWriter();
            var coded = false;
            var skippedSubbands = 0;

            foreach (var band in bands)
            {
                if (band.Count == 0)
                {
                    continue;
                }

                // A one-block tag tree contains just the leaf and encodes its value directly.
                var single = band.GridWidth == 1 && band.GridHeight == 1 ? band.GetBlock(0, 0) : null;
                var inclusion = single == null ? HtPacketTree.FromInclusion(band) : null;
                if (single != null ? single.PassCount <= 0 || single.Data.Length == 0 : inclusion!.IsEmpty)
                {
                    if (coded)
                    {
                        header.WriteBit(0);
                    }
                    else
                    {
                        skippedSubbands++;
                    }

                    continue;
                }

                if (!coded)
                {
                    header.WriteBit(1);
                    for (var i = 0; i < skippedSubbands; i++)
                    {
                        header.WriteBit(0);
                    }

                    coded = true;
                }

                if (single != null)
                {
                    header.WriteBit(1);
                    for (var i = 0; i < single.ZeroBitPlanes; i++)
                    {
                        header.WriteBit(0);
                    }
                    header.WriteBit(1);
                    WriteCleanupLength(header, single.Data.Length);
                    continue;
                }

                var inclusionFlags = new HtPacketTree(band.GridWidth, band.GridHeight, 0);
                var mmsb = HtPacketTree.FromMissingMostSignificantBits(band);
                var mmsbFlags = new HtPacketTree(band.GridWidth, band.GridHeight, 0);
                for (var y = 0; y < band.GridHeight; y++)
                {
                    for (var x = 0; x < band.GridWidth; x++)
                    {
                        var block = band.GetBlock(x, y);
                        var emptyBlock = false;
                        for (var levelPlusOne = inclusion!.Levels; levelPlusOne > 0; levelPlusOne--)
                        {
                            var level = levelPlusOne - 1;
                            if (inclusionFlags.Get(x >> level, y >> level, level) == 0)
                            {
                                var skipped = inclusion.Get(x >> level, y >> level, level) - inclusion.Get(x >> levelPlusOne, y >> levelPlusOne, levelPlusOne);
                                header.WriteBit(1 - skipped);
                                inclusionFlags.Set(x >> level, y >> level, level, 1);
                            }

                            emptyBlock = inclusion.Get(x >> level, y >> level, level) != 0;
                            if (emptyBlock)
                            {
                                break;
                            }
                        }

                        if (emptyBlock || block == null || block.PassCount == 0 || block.Data.Length == 0)
                        {
                            continue;
                        }

                        var missing = 0;
                        for (var levelPlusOne = mmsb.Levels; levelPlusOne > 0; levelPlusOne--)
                        {
                            var level = levelPlusOne - 1;
                            missing = mmsb.Get(x >> levelPlusOne, y >> levelPlusOne, levelPlusOne);
                            if (mmsbFlags.Get(x >> level, y >> level, level) != 0)
                            {
                                continue;
                            }

                            var zeros = mmsb.Get(x >> level, y >> level, level) - missing;
                            for (var i = 0; i < zeros; i++)
                            {
                                header.WriteBit(0);
                            }

                            header.WriteBit(1);
                            mmsbFlags.Set(x >> level, y >> level, level, 1);
                        }

                        WriteCleanupLength(header, block.Data.Length);
                    }
                }

            }

            if (!coded)
            {
                output.Add(0);
                return;
            }

            header.Align();
            output.AddRange(header.Bytes);
            foreach (var band in bands)
            foreach (var block in band.Blocks)
            {
                if (block.PassCount > 0 && block.Data.Length > 0)
                {
                    output.AddRange(block.Data);
                }
            }
        }

        private static void WriteCleanupLength(Jpeg2000PacketBitWriter header, int length)
        {
            header.WriteBit(0);
            var bits = Math.Max(0, BitLength(length) - 3);
            for (var i = 0; i < bits; i++)
            {
                header.WriteBit(1);
            }

            header.WriteBit(0);
            header.WriteBits(length, bits + 3);
        }

        private static List<HtPacketBand> SplitBands(IReadOnlyList<Jpeg2000EncodedBlock> blocks)
        {
            var bands = new List<HtPacketBand>();
            var offset = 0;
            while (offset < blocks.Count)
            {
                var block = blocks[offset];
                var count = Math.Max(1, block.GridWidth * block.GridHeight);
                var band = new HtPacketBand(block.GridWidth, block.GridHeight);
                for (var i = 0; i < count && offset + i < blocks.Count; i++)
                {
                    band.Add(blocks[offset + i]);
                }

                bands.Add(band);
                offset += count;
            }

            return bands;
        }

        private static int BitLength(int value)
        {
            var bits = 0;
            while (value > 0)
            {
                bits++;
                value >>= 1;
            }

            return bits;
        }

        private static List<Jpeg2000EncodedBlock>[][][] GroupBlocksByPrecinct(
            IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components)
        {
            var result = new List<Jpeg2000EncodedBlock>[components.Count][][];
            for (var componentIndex = 0; componentIndex < components.Count; componentIndex++)
            {
                result[componentIndex] = new List<Jpeg2000EncodedBlock>[components[componentIndex].Count][];
                for (var resolution = 0; resolution < components[componentIndex].Count; resolution++)
                {
                    var blocks = components[componentIndex][resolution];
                    var maxPrecinct = 0;
                    foreach (var block in blocks)
                    {
                        maxPrecinct = Math.Max(maxPrecinct, block.Precinct);
                    }

                    var groups = new List<Jpeg2000EncodedBlock>[maxPrecinct + 1];
                    for (var precinct = 0; precinct < groups.Length; precinct++)
                    {
                        groups[precinct] = new List<Jpeg2000EncodedBlock>();
                    }

                    foreach (var block in blocks)
                    {
                        groups[block.Precinct].Add(block);
                    }

                    result[componentIndex][resolution] = groups;
                }
            }

            return result;
        }

        private static IEnumerable<Jpeg2000PacketModel> EnumeratePackets(
            List<Jpeg2000EncodedBlock>[][][] components,
            Jpeg2000ProgressionOrder progressionOrder,
            int decompositionLevels)
        {
            switch (progressionOrder)
            {
                case Jpeg2000ProgressionOrder.LRCP:
                    for (var layer = 0; layer < 1; layer++)
                    for (var resolution = 0; resolution <= decompositionLevels; resolution++)
                    for (var component = 0; component < components.Length; component++)
                    for (var precinct = 0; precinct <= MaxPrecinct(components, resolution, component); precinct++)
                    {
                        if (HasPrecinct(components[component][resolution], precinct))
                        {
                            yield return new Jpeg2000PacketModel(layer, resolution, component, precinct);
                        }
                    }

                    yield break;
                case Jpeg2000ProgressionOrder.RPCL:
                    for (var resolution = 0; resolution <= decompositionLevels; resolution++)
                    for (var precinct = 0; precinct <= MaxPrecinct(components, resolution); precinct++)
                    for (var component = 0; component < components.Length; component++)
                    for (var layer = 0; layer < 1; layer++)
                    {
                        if (HasPrecinct(components[component][resolution], precinct))
                        {
                            yield return new Jpeg2000PacketModel(layer, resolution, component, precinct);
                        }
                    }

                    yield break;
                default:
                    foreach (var packet in Jpeg2000ProgressionOrderIterator.Enumerate(progressionOrder, 1, decompositionLevels + 1, components.Length, 1))
                    {
                        yield return packet;
                    }

                    yield break;
            }
        }

        private static bool HasPrecinct(List<Jpeg2000EncodedBlock>[] precincts, int precinct)
        {
            return precincts.Length == 1 && precinct == 0 && precincts[0].Count == 0
                || precinct < precincts.Length && precincts[precinct].Count != 0;
        }

        private static int MaxPrecinct(List<Jpeg2000EncodedBlock>[][][] components, int resolution, int? component = null)
        {
            var max = 0;
            var c0 = component ?? 0;
            var c1 = component ?? components.Length - 1;
            for (var c = c0; c <= c1; c++)
            {
                max = Math.Max(max, components[c][resolution].Length - 1);
            }

            return max;
        }

        private static Jpeg2000StandardComponent CreateBlockGeometry(DicomPixelData pixel, int precision, int levels)
        {
            var component = new Jpeg2000StandardComponent(0, 0, 0, pixel.Width, pixel.Height, levels, precision, isSigned: true, allocateCoefficients: false);
            component.BuildCodeBlocks(CodeBlockWidth, CodeBlockHeight);
            return component;
        }

        private readonly Jpeg2000HtStandardCleanupPassEncoder _cleanup = new Jpeg2000HtStandardCleanupPassEncoder();

        private List<List<Jpeg2000EncodedBlock>> BuildHtCodeBlocksByResolution(int[] coefficients, int width,
            Jpeg2000StandardComponent component, int[] exponents, int[] scaled)
        {
            return Jpeg2000BlockProcessing.Encode(component, (block, band, resolution, precinct) =>
            {
                var kMax = exponents[Jpeg2000QuantizationTable.SubbandIndex(resolution, band.Orientation)] - 1;
                var missingMostSignificantBits = kMax - 1;
                var shift = 31 - kMax;
                var significant = ToReversibleSignMagnitudeBlock(
                    coefficients, block.Y0 * width + block.X0, width, block.Width, block.Height, shift, scaled);
                var data = significant
                    ? _cleanup.EncodePaddedBlock(scaled, block.Width, block.Height, missingMostSignificantBits)
                    : Array.Empty<byte>();

                return new Jpeg2000EncodedBlock(
                    block.LocalX,
                    block.LocalY,
                    band.CodeBlockCountX,
                    band.CodeBlockCountY,
                    data.Length == 0 ? 0 : missingMostSignificantBits,
                    data.Length == 0 ? 0 : 1,
                    data,
                    Array.Empty<int>(),
                    Array.Empty<byte[]>(),
                    resolution,
                    block.Orientation,
                    precinct);
            });
        }

        private static bool ToReversibleSignMagnitudeBlock(
            int[] coefficients, int first, int stride, int width, int height, int shift, int[] scaled)
        {
            var lanes = Vector<int>.Count;
            var vectorEnd = Vector.IsHardwareAccelerated ? width - width % lanes : 0;
            var vectorCombined = Vector<int>.Zero;
            var overflow = Vector<int>.Zero;
            var combined = 0;
            var scale = new Vector<int>(1 << shift);
            var signBit = new Vector<int>(int.MinValue);
            var scaledStride = (width + 1) & ~1;
            for (var y = 0; y < height; y++)
            {
                var source = first + y * stride;
                var target = y * scaledStride;
                var x = 0;
                for (; x < vectorEnd; x += lanes)
                {
                    var values = new Vector<int>(coefficients, source + x);
                    var signs = Vector.LessThan(values, Vector<int>.Zero) & signBit;
                    vectorCombined |= values;
                    overflow |= Vector.Equals(values, signBit);
                    ((Vector.Abs(values) * scale) | signs).CopyTo(scaled, target + x);
                }

                for (; x < width; x++)
                {
                    var value = coefficients[source + x];
                    combined |= value;
                    var sign = value < 0 ? int.MinValue : 0;
                    scaled[target + x] = sign | (Math.Abs(value) << shift);
                }

                if (width != scaledStride)
                {
                    scaled[target + width] = 0;
                }
            }

            if ((height & 1) != 0)
            {
                Array.Clear(scaled, height * scaledStride, scaledStride);
            }

            if (!Vector.EqualsAll(overflow, Vector<int>.Zero))
            {
                throw new OverflowException();
            }

            return combined != 0 || !Vector.EqualsAll(vectorCombined, Vector<int>.Zero);
        }

        private List<List<Jpeg2000EncodedBlock>> BuildHtIrreversibleCodeBlocksByResolution(float[] coefficients, int width,
            Jpeg2000StandardComponent component, (int MissingBits, int Threshold, float InverseDelta)[] quantization, int[] scaled)
        {
            return Jpeg2000BlockProcessing.Encode(component, (block, band, resolution, precinct) =>
            {
                var (missingMostSignificantBits, threshold, deltaInv) =
                    quantization[Jpeg2000QuantizationTable.SubbandIndex(resolution, band.Orientation)];
                var significant = Jpeg2000HtIrreversibleQuantization.ToSignMagnitudeBlock(
                    coefficients, block.Y0 * width + block.X0, width, block.Width, block.Height,
                    deltaInv, scaled, threshold);
                var data = significant
                    ? _cleanup.EncodePaddedBlock(scaled, block.Width, block.Height, missingMostSignificantBits)
                    : Array.Empty<byte>();

                return new Jpeg2000EncodedBlock(
                    block.LocalX,
                    block.LocalY,
                    band.CodeBlockCountX,
                    band.CodeBlockCountY,
                    data.Length == 0 ? 0 : missingMostSignificantBits,
                    data.Length == 0 ? 0 : 1,
                    data,
                    Array.Empty<int>(),
                    Array.Empty<byte[]>(),
                    resolution,
                    block.Orientation,
                    precinct);
            });
        }

        private static int GainBits(int orientation)
        {
            return orientation == 3 ? 2 : orientation == 0 ? 0 : 1;
        }

        private static void ReadReversibleComponents(byte[] frame, int[][] planes, int bitsAllocated, int bitsStored, bool isSigned)
        {
            var bytesPerSample = bitsAllocated / 8;
            var count = frame.Length / bytesPerSample / planes.Length;
            var bias = 1 << (bitsStored - 1);
            var sign = isSigned ? bias : 0;
            var mask = (1 << bitsStored) - 1;
            var luma = planes[0];
            if (planes.Length == 1)
            {
                var i = ReadMono16Vectors(frame, mask, sign, bias, bytesPerSample, luma, null, 1f);
                for (; i < count; i++)
                {
                    luma[i] = ReadCentered(frame, i * bytesPerSample, bytesPerSample, mask, sign, bias);
                }
                return;
            }

            var db = planes[1];
            var dr = planes[2];
            for (var i = 0; i < count; i++)
            {
                var offset = i * 3 * bytesPerSample;
                var r = ReadCentered(frame, offset, bytesPerSample, mask, sign, bias);
                var g = ReadCentered(frame, offset + bytesPerSample, bytesPerSample, mask, sign, bias);
                var b = ReadCentered(frame, offset + 2 * bytesPerSample, bytesPerSample, mask, sign, bias);
                luma[i] = (r + 2 * g + b) >> 2;
                db[i] = b - g;
                dr[i] = r - g;
            }
        }

        private static void ReadIrreversibleComponents(byte[] frame, float[][] planes, int bitsAllocated, int bitsStored, bool isSigned)
        {
            var bytesPerSample = bitsAllocated / 8;
            var count = frame.Length / bytesPerSample / planes.Length;
            var bias = 1 << (bitsStored - 1);
            var sign = isSigned ? bias : 0;
            var mask = (1 << bitsStored) - 1;
            var multiplier = 1.0f / (1 << bitsStored);
            var luma = planes[0];
            if (planes.Length == 1)
            {
                var i = ReadMono16Vectors(frame, mask, sign, bias, bytesPerSample, null, luma, multiplier);
                for (; i < count; i++)
                {
                    luma[i] = ReadCentered(frame, i * bytesPerSample, bytesPerSample, mask, sign, bias) * multiplier;
                }
                return;
            }

            var cb = planes[1];
            var cr = planes[2];
            for (var i = 0; i < count; i++)
            {
                var offset = i * 3 * bytesPerSample;
                var r = ReadCentered(frame, offset, bytesPerSample, mask, sign, bias) * multiplier;
                var g = ReadCentered(frame, offset + bytesPerSample, bytesPerSample, mask, sign, bias) * multiplier;
                var b = ReadCentered(frame, offset + 2 * bytesPerSample, bytesPerSample, mask, sign, bias) * multiplier;
                Jpeg2000HtColorTransform.ForwardIct(r, g, b, out var y, out var u, out var v);
                luma[i] = (float)y;
                cb[i] = (float)u;
                cr[i] = (float)v;
            }
        }

        private static int ReadMono16Vectors(byte[] frame, int mask, int sign, int bias, int bytesPerSample,
            int[]? integers, float[]? samples, float multiplier)
        {
            if (bytesPerSample != 2 || !BitConverter.IsLittleEndian || !Vector.IsHardwareAccelerated) { return 0; }
            var storedMask = new Vector<ushort>((ushort)mask);
            var signBit = new Vector<ushort>((ushort)sign);
            var center = new Vector<int>(bias);
            var scale = new Vector<float>(multiplier);
            var i = 0;
            for (; i <= frame.Length / 2 - Vector<ushort>.Count; i += Vector<ushort>.Count)
            {
                var words = Vector.AsVectorUInt16(new Vector<byte>(frame, 2 * i));
                Vector.Widen((words & storedMask) ^ signBit, out var low, out var high);
                var first = Vector.AsVectorInt32(low) - center;
                var second = Vector.AsVectorInt32(high) - center;
                if (integers != null)
                {
                    first.CopyTo(integers, i);
                    second.CopyTo(integers, i + Vector<int>.Count);
                }
                else
                {
                    (Vector.ConvertToSingle(first) * scale).CopyTo(samples!, i);
                    (Vector.ConvertToSingle(second) * scale).CopyTo(samples!, i + Vector<int>.Count);
                }
            }
            return i;
        }

        private static int ReadCentered(byte[] frame, int offset, int bytesPerSample, int mask, int sign, int bias)
        {
            var value = bytesPerSample == 1 ? frame[offset] : frame[offset] | (frame[offset + 1] << 8);
            return ((value & mask) ^ sign) - bias;
        }

        private sealed class HtPacketBand
        {
            private readonly Jpeg2000EncodedBlock?[] _blocks;

            public HtPacketBand(int gridWidth, int gridHeight)
            {
                GridWidth = Math.Max(1, gridWidth);
                GridHeight = Math.Max(1, gridHeight);
                _blocks = new Jpeg2000EncodedBlock?[GridWidth * GridHeight];
                Blocks = new List<Jpeg2000EncodedBlock>();
            }

            public int GridWidth { get; }

            public int GridHeight { get; }

            public List<Jpeg2000EncodedBlock> Blocks { get; }

            public int Count => Blocks.Count;

            public void Add(Jpeg2000EncodedBlock block)
            {
                Blocks.Add(block);
                if (block.X >= 0 && block.X < GridWidth && block.Y >= 0 && block.Y < GridHeight)
                {
                    _blocks[block.X + (block.Y * GridWidth)] = block;
                }
            }

            public Jpeg2000EncodedBlock? GetBlock(int x, int y)
            {
                return x >= 0 && x < GridWidth && y >= 0 && y < GridHeight
                    ? _blocks[x + (y * GridWidth)]
                    : null;
            }
        }

        private sealed class HtPacketTree
        {
            private readonly int[] _widths;
            private readonly int[] _heights;
            private readonly int[][] _values;

            public HtPacketTree(int width, int height, int initialValue)
            {
                width = Math.Max(1, width);
                height = Math.Max(1, height);
                Levels = 1 + Math.Max(Log2Ceil(width), Log2Ceil(height));
                _widths = new int[Levels + 1];
                _heights = new int[Levels + 1];
                _values = new int[Levels + 1][];
                for (var level = 0; level <= Levels; level++)
                {
                    _widths[level] = Math.Max(1, (width + (1 << level) - 1) >> level);
                    _heights[level] = Math.Max(1, (height + (1 << level) - 1) >> level);
                    _values[level] = new int[_widths[level] * _heights[level]];
                    for (var i = 0; i < _values[level].Length; i++)
                    {
                        _values[level][i] = initialValue;
                    }
                }

                _values[Levels][0] = 0;
            }

            public int Levels { get; }

            public bool IsEmpty => Get(0, 0, Levels - 1) != 0;

            public int Get(int x, int y, int level)
            {
                if (level < 0 || level >= _values.Length)
                {
                    return 0;
                }

                var offset = x + y * _widths[level];
                return offset < _values[level].Length ? _values[level][offset] : byte.MaxValue;
            }

            public void Set(int x, int y, int level, int value)
            {
                if (level < 0 || level >= _values.Length)
                {
                    return;
                }

                _values[level][x + (y * _widths[level])] = value;
            }

            public static HtPacketTree FromInclusion(HtPacketBand band)
            {
                var tree = new HtPacketTree(band.GridWidth, band.GridHeight, 1);
                foreach (var block in band.Blocks)
                {
                    tree.Set(block.X, block.Y, 0, block.PassCount > 0 && block.Data.Length > 0 ? 0 : 1);
                }

                tree.PropagateMin();
                return tree;
            }

            public static HtPacketTree FromMissingMostSignificantBits(HtPacketBand band)
            {
                var tree = new HtPacketTree(band.GridWidth, band.GridHeight, 0);
                foreach (var block in band.Blocks)
                {
                    tree.Set(block.X, block.Y, 0, block.ZeroBitPlanes);
                }

                tree.PropagateMin();
                return tree;
            }

            private void PropagateMin()
            {
                for (var level = 1; level < Levels; level++)
                {
                    for (var y = 0; y < _heights[level]; y++)
                    {
                        for (var x = 0; x < _widths[level]; x++)
                        {
                            // OpenJPH addresses edge children using the same flat stride as interior children.
                            var a = Get(2 * x, 2 * y, level - 1);
                            var b = Get(2 * x + 1, 2 * y, level - 1);
                            var c = Get(2 * x, 2 * y + 1, level - 1);
                            var d = Get(2 * x + 1, 2 * y + 1, level - 1);
                            Set(x, y, level, Math.Min(Math.Min(a, b), Math.Min(c, d)));
                        }
                    }
                }

                Set(0, 0, Levels, 0);
            }

            private static int Log2Ceil(int value)
            {
                var floor = 0;
                var probe = value;
                while (probe > 1)
                {
                    probe >>= 1;
                    floor++;
                }

                return (value & (value - 1)) == 0 ? floor : floor + 1;
            }
        }
    }
}

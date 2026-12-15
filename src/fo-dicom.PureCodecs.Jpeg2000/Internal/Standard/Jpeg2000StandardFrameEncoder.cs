using System;
using System.Buffers;
using System.Collections.Generic;
using FellowOakDicom.Imaging;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal sealed class Jpeg2000StandardFrameEncoder
    {
        private const int DefaultLevels = 5;
        private const int CodeBlockWidth = 64;
        private const int CodeBlockHeight = 64;
        private const int DefaultIrreversibleQuality = 80;
        private const int Tier1FractionalBits = 6;
        private const double DoubleMachineEpsilon = 2.2204460492503131E-16;

        public byte[] Encode(
            DicomPixelData pixelData,
            byte[] frame,
            bool irreversible,
            Jpeg2000ProgressionOrder progressionOrder,
            int layerCount,
            bool usesMultipleComponentTransform,
            bool encodeSignedPixelValuesAsUnsigned,
            double rate,
            double[]? layerRates = null,
            bool preserveSmallFrameQuality = false)
        {
            if (pixelData.SamplesPerPixel != 1 && pixelData.SamplesPerPixel != 3)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 standard encoder currently supports monochrome and RGB frames only.");
            }

            var width = pixelData.Width;
            var height = pixelData.Height;
            var precision = pixelData.BitsStored;
            var isSigned = pixelData.PixelRepresentation == PixelRepresentation.Signed && !encodeSignedPixelValuesAsUnsigned;
            var components = ReadComponentSamples(frame, pixelData.SamplesPerPixel, pixelData.BitsAllocated, precision, isSigned, encodeSignedPixelValuesAsUnsigned);
            var rateControlSourceByteLength = CalculateRateControlSourceByteLength(frame.Length, precision, pixelData.BitsAllocated);
            if (preserveSmallFrameQuality && rateControlSourceByteLength < 4096 && (components.Length > 1 || layerCount > 1))
            {
                layerRates = null;
            }

            ApplyForwardLevelShift(components, precision, isSigned);

            var irreversibleSteps = irreversible ? Jpeg2000QuantizationTable.CreateIrreversibleSteps(DefaultLevels, DefaultIrreversibleQuality) : Array.Empty<double>();
            var irreversibleEncodedSteps = irreversible ? EncodeIrreversibleSteps(irreversibleSteps, precision) : Array.Empty<ushort>();
            var mainHeaderBytesBeforeSot = EstimateMainHeaderBytesBeforeSot(pixelData.SamplesPerPixel, irreversible);
            var tileData = irreversible
                ? EncodeIrreversibleComponents(components, width, height, precision, irreversibleEncodedSteps, usesMultipleComponentTransform, rateControlSourceByteLength, layerCount, layerRates, mainHeaderBytesBeforeSot, progressionOrder)
                : EncodeReversibleComponents(components, width, height, precision, usesMultipleComponentTransform, layerCount, rateControlSourceByteLength, layerRates, mainHeaderBytesBeforeSot, progressionOrder);
            var writer = new Jpeg2000CodestreamWriter();
            writer.WriteStandalone(Jpeg2000Marker.SOC);
            writer.WriteSegment(Jpeg2000Marker.SIZ, Jpeg2000MarkerPayloadBuilder.CreateSize(width, height, precision, isSigned, pixelData.SamplesPerPixel));
            writer.WriteSegment(Jpeg2000Marker.COD, CreateCodingStylePayload(irreversible, progressionOrder, layerCount, usesMultipleComponentTransform));
            writer.WriteSegment(
                Jpeg2000Marker.QCD,
                irreversible
                    ? Jpeg2000MarkerPayloadBuilder.CreateIrreversibleQuantization(precision, irreversibleSteps)
                    : Jpeg2000MarkerPayloadBuilder.CreateReversibleQuantization(precision, DefaultLevels));
            writer.WriteSegment(Jpeg2000Marker.COM, CreateCommentPayload());
            writer.WriteSegment(Jpeg2000Marker.SOT, Jpeg2000MarkerPayloadBuilder.CreateStartOfTile(tileData.Length));
            writer.WriteStandalone(Jpeg2000Marker.SOD);
            writer.WriteRaw(tileData);
            writer.WriteStandalone(Jpeg2000Marker.EOC);
            return writer.ToArray();
        }

        private static byte[] EncodeReversibleTile(int[] samples, int width, int height, int precision)
        {
            return EncodeReversibleTileLayered(samples, width, height, precision, layerCount: 1);
        }

        private static byte[] EncodeReversibleTileLayered(int[] samples, int width, int height, int precision, int layerCount, int sourceByteLength = 0, double[]? layerRates = null, int mainHeaderBytesBeforeSot = 0)
        {
            var coefficients = Jpeg2000StandardWavelet.Forward53Classic(samples, width, height, DefaultLevels, 0, 0);
            return EncodePackets(coefficients, width, height, precision, reversible: true, layerCount: layerCount, sourceByteLength: sourceByteLength, layerRates: layerRates, mainHeaderBytesBeforeSot: mainHeaderBytesBeforeSot);
        }

        private static byte[] EncodeIrreversibleTile(int[] samples, int width, int height, int precision, double[] steps, ushort[] encodedSteps, double rate, int sourceByteLength, int layerCount = 1, double[]? layerRates = null, int mainHeaderBytesBeforeSot = 0)
        {
            var values = Array.ConvertAll(samples, sample => (float)sample);
            Jpeg2000StandardIrreversibleWavelet.Forward97InPlace(values, width, height, DefaultLevels);
            var coefficients = QuantizeIrreversibleOpenJpeg(values, width, height, encodedSteps, precision);
            return EncodePackets(coefficients, width, height, precision, reversible: false, layerCount: layerCount, sourceByteLength: sourceByteLength, layerRates: layerRates, mainHeaderBytesBeforeSot: mainHeaderBytesBeforeSot, encodedSteps: encodedSteps);
        }

        private static byte[] EncodeReversibleComponents(int[][] components, int width, int height, int precision, bool usesMultipleComponentTransform, int layerCount, int sourceByteLength, double[]? layerRates, int mainHeaderBytesBeforeSot, Jpeg2000ProgressionOrder progressionOrder)
        {
            if (components.Length == 3 && usesMultipleComponentTransform)
            {
                ApplyForwardRct(components);
            }

            var encodedComponents = new List<List<List<Jpeg2000EncodedBlock>>>(components.Length);
            foreach (var component in components)
            {
                Jpeg2000StandardWavelet.Forward53InPlace(component, width, height, DefaultLevels, 0, 0);
                encodedComponents.Add(BuildCodeBlocksByResolution(
                    component,
                    width,
                    height,
                    precision,
                    reversible: true,
                    encodedSteps: null,
                    componentIndex: encodedComponents.Count,
                    mctNorms: usesMultipleComponentTransform ? ReversibleMctNorms() : null));
            }

            return EncodePackets(encodedComponents, layerCount, sourceByteLength, layerRates, mainHeaderBytesBeforeSot, reversible: true, progressionOrder: progressionOrder);
        }

        private static byte[] EncodeIrreversibleComponents(int[][] components, int width, int height, int precision, ushort[] encodedSteps, bool usesMultipleComponentTransform, int sourceByteLength, int layerCount, double[]? layerRates, int mainHeaderBytesBeforeSot, Jpeg2000ProgressionOrder progressionOrder)
        {
            var values = new float[components.Length][];
            var encodedComponents = new List<List<List<Jpeg2000EncodedBlock>>>(values.Length);
            var pixelCount = width * height;
            try
            {
                for (var i = 0; i < components.Length; i++)
                {
                    var plane = values[i] = ArrayPool<float>.Shared.Rent(pixelCount);
                    var samples = components[i];
                    for (var j = 0; j < pixelCount; j++) { plane[j] = samples[j]; }
                }
                if (values.Length == 3 && usesMultipleComponentTransform)
                {
                    ApplyForwardIct(values, pixelCount);
                }
                for (var i = 0; i < components.Length; i++)
                {
                    Jpeg2000StandardIrreversibleWavelet.Forward97InPlace(values[i], width, height, DefaultLevels);
                    QuantizeInto(values[i], components[i], width, height, encodedSteps, precision);
                    encodedComponents.Add(BuildCodeBlocksByResolution(components[i], width, height, precision,
                        reversible: false, encodedSteps: encodedSteps, componentIndex: i,
                        mctNorms: usesMultipleComponentTransform ? IrreversibleMctNorms() : null));
                }
            }
            finally
            {
                foreach (var plane in values)
                {
                    if (plane != null) { ArrayPool<float>.Shared.Return(plane); }
                }
            }

            return EncodePackets(encodedComponents, layerCount, sourceByteLength, layerRates, mainHeaderBytesBeforeSot, reversible: false, progressionOrder: progressionOrder);
        }

        private static int CalculateRateControlSourceByteLength(int frameByteLength, int bitsStored, int bitsAllocated)
        {
            if (frameByteLength <= 0 || bitsStored <= 0 || bitsAllocated <= 0 || bitsStored >= bitsAllocated)
            {
                return frameByteLength;
            }

            return (int)Math.Min(int.MaxValue, ((long)frameByteLength * bitsStored + bitsAllocated - 1) / bitsAllocated);
        }

        private static int[] QuantizeIrreversible(double[] coefficients, int width, int height, double[] steps)
        {
            var quantized = new int[coefficients.Length];
            var component = new Jpeg2000StandardComponent(0, 0, 0, width, height, DefaultLevels, precision: 1, isSigned: true, allocateCoefficients: false);
            component.BuildCodeBlocks(CodeBlockWidth, CodeBlockHeight);
            for (var resolution = 0; resolution <= DefaultLevels; resolution++)
            {
                foreach (var precinct in component.GetPrecincts(resolution))
                {
                    foreach (var band in component.GetBands(resolution, precinct))
                    {
                        var stepIndex = Jpeg2000QuantizationTable.SubbandIndex(resolution, band.Orientation);
                        var step = stepIndex >= 0 && stepIndex < steps.Length ? steps[stepIndex] : 1.0;
                        foreach (var block in band.CodeBlocks)
                        {
                            for (var y = block.Y0; y < block.Y0 + block.Height; y++)
                            {
                                for (var x = block.X0; x < block.X0 + block.Width; x++)
                                {
                                    var offset = (y * width) + x;
                                    quantized[offset] = RoundToEven((float)((float)coefficients[offset] / (float)step * (1 << Tier1FractionalBits)));
                                }
                            }
                        }
                    }
                }
            }

            return quantized;
        }

        private static int[] QuantizeIrreversibleOpenJpeg(float[] coefficients, int width, int height, ushort[] encodedSteps, int precision)
        {
            var quantized = new int[coefficients.Length];
            QuantizeInto(coefficients, quantized, width, height, encodedSteps, precision);
            return quantized;
        }

        private static void QuantizeInto(float[] coefficients, int[] quantized, int width, int height, ushort[] encodedSteps, int precision)
        {
            var component = new Jpeg2000StandardComponent(0, 0, 0, width, height, DefaultLevels, precision: 1, isSigned: true, allocateCoefficients: false);
            component.BuildCodeBlocks(CodeBlockWidth, CodeBlockHeight);
            for (var resolution = 0; resolution <= DefaultLevels; resolution++)
            {
                foreach (var precinct in component.GetPrecincts(resolution))
                {
                    foreach (var band in component.GetBands(resolution, precinct))
                    {
                        var step = (float)ResolveEncodedStepSize(encodedSteps, precision, resolution, band.Orientation);
                        foreach (var block in band.CodeBlocks)
                        {
                            for (var y = block.Y0; y < block.Y0 + block.Height; y++)
                            {
                                for (var x = block.X0; x < block.X0 + block.Width; x++)
                                {
                                    var offset = (y * width) + x;
                                    quantized[offset] = RoundToEven(coefficients[offset] / step * (1 << Tier1FractionalBits));
                                }
                            }
                        }
                    }
                }
            }

        }

        private static byte[] EncodePackets(int[] coefficients, int width, int height, int precision, bool reversible, int layerCount, int sourceByteLength = 0, double[]? layerRates = null, int mainHeaderBytesBeforeSot = 0, ushort[]? encodedSteps = null)
        {
            return EncodePackets(
                new List<List<List<Jpeg2000EncodedBlock>>> { BuildCodeBlocksByResolution(coefficients, width, height, precision, reversible, encodedSteps) },
                layerCount,
                sourceByteLength,
                layerRates,
                mainHeaderBytesBeforeSot,
                reversible,
                Jpeg2000ProgressionOrder.LRCP);
        }

        private static byte[] EncodePackets(
            IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components,
            int layerCount,
            int sourceByteLength,
            double[]? layerRates,
            int mainHeaderBytesBeforeSot,
            bool reversible,
            Jpeg2000ProgressionOrder progressionOrder)
        {
            var allBlocks = FlattenBlocks(components);
            var layerTargets = CreateLayerByteTargets(layerRates, Math.Max(1, layerCount), sourceByteLength, mainHeaderBytesBeforeSot);
            var layerSelections = AllocateLayerSelections(allBlocks, layerTargets, reversible);
            var layeredComponents = new List<List<List<Jpeg2000EncodedBlock[]>>>(layerSelections.Count);
            foreach (var selected in layerSelections)
            {
                layeredComponents.Add(ProjectLayerComponents(components, selected));
            }

            var packetEncoders = new Dictionary<(int Component, int Resolution, int Precinct), Jpeg2000StandardPacketEncoder.LayeredPacketEncoder>();
            for (var component = 0; component < components.Count; component++)
            {
                for (var resolution = 0; resolution < components[component].Count; resolution++)
                {
                    var blocks = components[component][resolution];
                    for (var precinct = 0; precinct <= MaxPrecinct(blocks); precinct++)
                    {
                        var packetBlocks = FilterPrecinct(blocks, precinct);
                        if (packetBlocks.Count != 0)
                        {
                            packetEncoders.Add((component, resolution, precinct), Jpeg2000StandardPacketEncoder.CreateLayeredEncoder(packetBlocks));
                        }
                    }
                }
            }

            var packets = new List<byte[]>();
            var length = 0;
            foreach (var packet in EnumeratePackets(components, progressionOrder, layeredComponents.Count))
            {
                var key = (packet.ComponentIndex, packet.ResolutionLevel, packet.PrecinctIndex);
                if (packetEncoders.TryGetValue(key, out var packetEncoder))
                {
                    var packetBlocks = FilterPrecinct(
                        layeredComponents[packet.LayerIndex][packet.ComponentIndex][packet.ResolutionLevel],
                        packet.PrecinctIndex);
                    var bytes = packetEncoder.EncodePacket(packetBlocks, packet.LayerIndex);
                    packets.Add(bytes);
                    length = checked(length + bytes.Length);
                }
            }

            var result = new byte[length];
            var offset = 0;
            foreach (var packet in packets)
            {
                packet.AsSpan().CopyTo(result.AsSpan(offset));
                offset += packet.Length;
            }

            return result;
        }

        private static IEnumerable<Jpeg2000PacketModel> EnumeratePackets(
            IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components,
            Jpeg2000ProgressionOrder progressionOrder,
            int layerCount)
        {
            var precinctCount = MaxPrecinct(components) + 1;
            foreach (var packet in Jpeg2000ProgressionOrderIterator.Enumerate(
                progressionOrder,
                layerCount,
                DefaultLevels + 1,
                components.Count,
                precinctCount))
            {
                if (HasPrecinct(components[packet.ComponentIndex][packet.ResolutionLevel], packet.PrecinctIndex))
                {
                    yield return packet;
                }
            }
        }

        private static IReadOnlyList<Jpeg2000EncodedBlock> FilterPrecinct(
            IReadOnlyList<Jpeg2000EncodedBlock> blocks,
            int precinct)
        {
            var filtered = new List<Jpeg2000EncodedBlock>();
            foreach (var block in blocks)
            {
                if (block.Precinct == precinct)
                {
                    filtered.Add(block);
                }
            }

            return filtered;
        }

        private static bool HasPrecinct(IReadOnlyList<Jpeg2000EncodedBlock> blocks, int precinct)
        {
            foreach (var block in blocks)
            {
                if (block.Precinct == precinct)
                {
                    return true;
                }
            }

            return false;
        }

        private static int MaxPrecinct(IReadOnlyList<Jpeg2000EncodedBlock> blocks)
        {
            var max = 0;
            foreach (var block in blocks)
            {
                max = Math.Max(max, block.Precinct);
            }

            return max;
        }

        private static int MaxPrecinct(IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components)
        {
            var max = 0;
            foreach (var component in components)
            {
                foreach (var resolution in component)
                {
                    max = Math.Max(max, MaxPrecinct(resolution));
                }
            }

            return max;
        }

        private static List<List<Jpeg2000EncodedBlock>> BuildCodeBlocksByResolution(int[] coefficients, int width, int height, int precision, bool reversible, ushort[]? encodedSteps, int componentIndex = 0, double[]? mctNorms = null)
        {
            var geometry = new Jpeg2000StandardComponent(0, 0, 0, width, height, DefaultLevels, precision, isSigned: true, allocateCoefficients: false);
            geometry.BuildCodeBlocks(CodeBlockWidth, CodeBlockHeight);
            return Jpeg2000BlockProcessing.Encode(geometry, (block, band, resolution, precinct) =>
                EncodeBlock(coefficients, width, resolution, precision, reversible, encodedSteps, componentIndex, mctNorms, block, band, precinct));
        }

        private static List<List<Jpeg2000EncodedBlock[]>> ProjectLayerComponents(
            IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components,
            IReadOnlyDictionary<Jpeg2000EncodedBlock, int> selectedPasses)
        {
            var projectedComponents = new List<List<Jpeg2000EncodedBlock[]>>(components.Count);
            foreach (var component in components)
            {
                projectedComponents.Add(ProjectLayer(component, selectedPasses));
            }

            return projectedComponents;
        }

        private static List<List<Jpeg2000EncodedBlock>> FlattenBlocks(IReadOnlyList<List<List<Jpeg2000EncodedBlock>>> components)
        {
            var flattened = new List<List<Jpeg2000EncodedBlock>>();
            foreach (var component in components)
            {
                foreach (var resolution in component)
                {
                    flattened.Add(resolution);
                }
            }

            return flattened;
        }

        private static List<Dictionary<Jpeg2000EncodedBlock, int>> AllocateLayerSelections(
            IReadOnlyList<List<Jpeg2000EncodedBlock>> blocksByResolution,
            IReadOnlyList<int> layerTargets,
            bool reversible)
        {
            var layerCount = Math.Max(1, layerTargets.Count);
            var layers = new List<Dictionary<Jpeg2000EncodedBlock, int>>(layerCount);
            if (layerCount == 1 && layerTargets[0] <= 0)
            {
                layers.Add(SelectAllPasses(blocksByResolution));
                return layers;
            }

            var selectedPasses = CreateZeroPassSelection(blocksByResolution);
            var baseEncoders = new Jpeg2000StandardPacketEncoder.LayeredPacketEncoder[blocksByResolution.Count];
            var trialEncoders = new Jpeg2000StandardPacketEncoder.LayeredPacketEncoder?[blocksByResolution.Count];
            var minSlope = double.MaxValue;
            var maxSlope = 0.0;
            for (var resolution = 0; resolution < blocksByResolution.Count; resolution++)
            {
                var blocks = blocksByResolution[resolution];
                baseEncoders[resolution] = Jpeg2000StandardPacketEncoder.CreateLayeredEncoder(blocks);
                foreach (var block in blocks)
                {
                    for (var pass = 1; pass <= block.PassCount && pass <= block.PassLengths.Length; pass++)
                    {
                        var slope = GetAdjacentPassSlope(block, pass);
                        if (slope < minSlope) { minSlope = slope; }
                        if (slope > maxSlope) { maxSlope = slope; }
                    }
                }
            }

            var baseBytes = 0;
            for (var layer = 0; layer < layerCount; layer++)
            {
                selectedPasses = layerTargets[layer] > 0
                    ? SelectRateControlledPasses(blocksByResolution, selectedPasses, baseEncoders, trialEncoders, baseBytes, layer,
                        layerTargets[layer], minSlope, maxSlope)
                    : SelectAllPasses(blocksByResolution);
                layers.Add(selectedPasses);
                if (layer + 1 < layerCount)
                {
                    var projected = ProjectLayer(blocksByResolution, selectedPasses);
                    for (var resolution = 0; resolution < projected.Count; resolution++)
                    {
                        if (projected[resolution].Length != 0)
                        {
                            baseBytes += baseEncoders[resolution].MeasurePacketLength(projected[resolution], layer);
                        }
                    }
                }
            }

            return layers;
        }

        private static Dictionary<Jpeg2000EncodedBlock, int> CreateZeroPassSelection(IReadOnlyList<List<Jpeg2000EncodedBlock>> blocksByResolution)
        {
            var selectedPasses = new Dictionary<Jpeg2000EncodedBlock, int>();
            foreach (var blocks in blocksByResolution)
            {
                foreach (var block in blocks)
                {
                    selectedPasses[block] = 0;
                }
            }

            return selectedPasses;
        }

        private static List<Jpeg2000EncodedBlock[]> ProjectLayer(
            IReadOnlyList<List<Jpeg2000EncodedBlock>> blocksByResolution,
            IReadOnlyDictionary<Jpeg2000EncodedBlock, int> selectedPasses)
        {
            var resolutions = new List<Jpeg2000EncodedBlock[]>(blocksByResolution.Count);
            foreach (var blocks in blocksByResolution)
            {
                var projected = new Jpeg2000EncodedBlock[blocks.Count];
                for (var index = 0; index < blocks.Count; index++)
                {
                    var block = blocks[index];
                    var finalPasses = selectedPasses.TryGetValue(block, out var passes) ? passes : 0;
                    projected[index] = block.TruncateToPasses(finalPasses);
                }

                resolutions.Add(projected);
            }

            return resolutions;
        }

        private static int[] CreateLayerByteTargets(double[]? layerRates, int layerCount, int sourceByteLength, int mainHeaderBytesBeforeSot)
        {
            var targets = new int[layerCount];
            for (var layer = 0; layer < targets.Length; layer++)
            {
                var rate = layerRates != null && layer < layerRates.Length ? layerRates[layer] : 0;
                targets[layer] = EstimateTargetTileBytes(rate, sourceByteLength);
            }

            ApplyOpenJpegHeaderBudget(targets, mainHeaderBytesBeforeSot);
            return targets;
        }

        private static void ApplyOpenJpegHeaderBudget(int[] targets, int mainHeaderBytesBeforeSot)
        {
            if (targets.Length == 0 || mainHeaderBytesBeforeSot <= 0)
            {
                return;
            }

            if (targets[0] > 0)
            {
                targets[0] = Math.Max(30, targets[0] - mainHeaderBytesBeforeSot);
            }

            for (var layer = 1; layer < targets.Length; layer++)
            {
                if (targets[layer] <= 0)
                {
                    continue;
                }

                targets[layer] -= mainHeaderBytesBeforeSot + (layer == targets.Length - 1 ? 2 : 0);
                if (targets[layer] < targets[layer - 1] + 10)
                {
                    targets[layer] = targets[layer - 1] + 20;
                }
            }
        }

        private static Dictionary<Jpeg2000EncodedBlock, int> SelectAllPasses(IReadOnlyList<List<Jpeg2000EncodedBlock>> blocksByResolution)
        {
            var selectedPasses = new Dictionary<Jpeg2000EncodedBlock, int>();
            foreach (var blocks in blocksByResolution)
            {
                foreach (var block in blocks)
                {
                    selectedPasses[block] = block.PassCount;
                }
            }

            return selectedPasses;
        }

        private static Jpeg2000EncodedBlock EncodeBlock(int[] coefficients, int width, int resolution, int precision, bool reversible, ushort[]? encodedSteps, int componentIndex, double[]? mctNorms, Jpeg2000StandardCodeBlock block, PrecinctBand band, int precinct)
        {
            var subbandBits = BandBitPlaneDepth(precision, resolution, block.Orientation, encodedSteps);
            var subbandLevel = DefaultLevels - resolution;
            var stepSize = encodedSteps != null
                ? ResolveEncodedStepSize(encodedSteps, precision, resolution, block.Orientation)
                : 1.0;
            var data = new Jpeg2000StandardTier1Encoder(
                    block.Width,
                    block.Height,
                    block.Orientation,
                    0,
                    subbandLevel,
                    reversible ? 1 : 0,
                    stepSize,
                    ResolveMctNorm(componentIndex, mctNorms),
                    reversible ? Tier1FractionalBits : 0)
                    .EncodeFromPlane(coefficients, block.Y0 * width + block.X0, width,
                        out var bitCount, out var passLengths, out var passDistortions);
            return new Jpeg2000EncodedBlock(
                block.LocalX,
                block.LocalY,
                band.CodeBlockCountX,
                band.CodeBlockCountY,
                Math.Max(0, subbandBits - bitCount),
                passLengths.Length,
                data,
                passLengths,
                Array.Empty<byte[]>(),
                passDistortions,
                resolution,
                block.Orientation,
                precinct);
        }

        private static List<Jpeg2000EncodedBlock> BuildCodeBlocks(int[] coefficients, int width, int height, int resolution, int precision, bool reversible, ushort[]? encodedSteps)
        {
            return BuildCodeBlocksByResolution(coefficients, width, height, precision, reversible, encodedSteps)[resolution];
        }

        private static int CalculateBitCount(int[] data)
        {
            var max = 0;
            foreach (var value in data)
            {
                var abs = value < 0 ? -value : value;
                if (abs > max)
                {
                    max = abs;
                }
            }

            if (max == 0)
            {
                return 0;
            }

            var bitPlane = 0;
            while (max > 0)
            {
                max >>= 1;
                bitPlane++;
            }

            return bitPlane;
        }

        private static double ResolveEncodedStepSize(ushort[] encodedSteps, int precision, int resolution, int orientation)
        {
            var index = Jpeg2000QuantizationTable.SubbandIndex(resolution, orientation);
            if (index < 0 || index >= encodedSteps.Length)
            {
                return 1.0;
            }

            return Jpeg2000QuantizationTable.DecodeStepSize(encodedSteps[index], precision + GainBits(orientation));
        }

        private static int GainBits(int orientation)
        {
            return orientation == 3 ? 2 : orientation == 0 ? 0 : 1;
        }

        private static int BandBitPlaneDepth(int precision, int resolution, int orientation, ushort[]? encodedSteps)
        {
            var index = Jpeg2000QuantizationTable.SubbandIndex(resolution, orientation);
            if (encodedSteps != null && index >= 0 && index < encodedSteps.Length)
            {
                return Jpeg2000QuantizationTable.BitPlaneDepth(encodedSteps[index], guardBits: 2);
            }

            return precision + GainBits(orientation) + 1;
        }

        private static ushort[] EncodeIrreversibleSteps(double[] steps, int precision)
        {
            var encoded = new ushort[steps.Length];
            for (var i = 0; i < steps.Length; i++)
            {
                encoded[i] = Jpeg2000QuantizationTable.EncodeStepSize(steps[i], precision);
            }

            return encoded;
        }

        private static int EstimateTargetTileBytes(double rate, int sourceByteLength)
        {
            if (rate <= 0)
            {
                return 0;
            }

            return Math.Max(1, (int)Math.Ceiling(sourceByteLength / rate));
        }

        private static int EstimateMainHeaderBytesBeforeSot(int componentCount, bool irreversible)
        {
            var siz = 38 + (3 * componentCount);
            var cod = 12;
            var qcd = irreversible ? 35 : 19;
            var com = 37;
            return 2 + SegmentBytes(siz) + SegmentBytes(cod) + SegmentBytes(qcd) + SegmentBytes(com);
        }

        private static int SegmentBytes(int segmentLength)
        {
            return 2 + segmentLength;
        }

        private static Dictionary<Jpeg2000EncodedBlock, int> SelectRateControlledPasses(
            IReadOnlyList<List<Jpeg2000EncodedBlock>> blocksByResolution,
            Dictionary<Jpeg2000EncodedBlock, int> previousPasses,
            Jpeg2000StandardPacketEncoder.LayeredPacketEncoder[] baseEncoders,
            Jpeg2000StandardPacketEncoder.LayeredPacketEncoder?[] trialEncoders,
            int baseBytes, int layer, int targetTileBytes, double low, double high)
        {
            if (high <= 0 || low == double.MaxValue) { return previousPasses; }

            var threshold = 0.0;
            var stableThreshold = 0.0;
            var measuredBlocks = new Jpeg2000EncodedBlock[blocksByResolution.Count][];
            var searches = new PassSearch[blocksByResolution.Count][];
            var packetLengths = new int[blocksByResolution.Count];
            for (var resolution = 0; resolution < blocksByResolution.Count; resolution++)
            {
                var blocks = blocksByResolution[resolution];
                measuredBlocks[resolution] = new Jpeg2000EncodedBlock[blocks.Count];
                searches[resolution] = new PassSearch[blocks.Count];
                for (var i = 0; i < blocks.Count; i++)
                {
                    searches[resolution][i].StartPass = previousPasses[blocks[i]];
                }
            }

            for (var iteration = 0; iteration < 128; iteration++)
            {
                var newThreshold = (low + high) / 2.0;
                if (threshold != 0.0 && Math.Abs(newThreshold - threshold) <= 0.5e-5 * threshold)
                {
                    break;
                }

                threshold = newThreshold;
                if (!FitsTileBudget(threshold))
                {
                    low = threshold;
                    continue;
                }

                high = threshold;
                stableThreshold = threshold;
            }

            var goodThreshold = stableThreshold == 0.0 ? threshold : stableThreshold;
            if (goodThreshold == 0.0) { return previousPasses; }
            var selected = new Dictionary<Jpeg2000EncodedBlock, int>(previousPasses.Count);
            for (var resolution = 0; resolution < blocksByResolution.Count; resolution++)
            {
                var blocks = blocksByResolution[resolution];
                for (var i = 0; i < blocks.Count; i++)
                {
                    selected.Add(blocks[i], searches[resolution][i].Select(blocks[i], goodThreshold));
                }
            }
            return selected;

            bool FitsTileBudget(double candidateThreshold)
            {
                var total = baseBytes;
                for (var resolution = 0; resolution < blocksByResolution.Count; resolution++)
                {
                    var blocks = blocksByResolution[resolution];
                    if (blocks.Count == 0) { continue; }

                    // Each resolution extends its own fixed previous-layer packet state.
                    var projected = measuredBlocks[resolution];
                    var changed = false;
                    for (var index = 0; index < blocks.Count; index++)
                    {
                        var block = blocks[index];
                        var passes = searches[resolution][index].Select(block, candidateThreshold);
                        if (projected[index]?.PassCount == passes) { continue; }
                        projected[index] = block.TruncateToPasses(passes);
                        changed = true;
                    }
                    if (changed)
                    {
                        var trial = trialEncoders[resolution] ??= Jpeg2000StandardPacketEncoder.CreateLayeredEncoder(blocks);
                        trial.CopyStateFrom(baseEncoders[resolution]);
                        packetLengths[resolution] = trial.MeasurePacketLength(projected, layer);
                    }
                    total += packetLengths[resolution];
                    if (total > targetTileBytes) { return false; }
                }
                return total <= targetTileBytes;
            }
        }

        private static double GetAdjacentPassSlope(Jpeg2000EncodedBlock block, int passCount)
        {
            if (passCount <= 0 || passCount > block.PassLengths.Length || passCount > block.PassDistortions.Length)
            {
                return double.NaN;
            }

            var previousPassCount = passCount - 1;
            var previousRate = previousPassCount <= 0 ? 0 : block.PassLengths[previousPassCount - 1];
            var nextRate = block.PassLengths[passCount - 1];
            var rateDelta = nextRate - previousRate;
            if (rateDelta == 0)
            {
                return double.NaN;
            }

            return GetDistortionDelta(block, previousPassCount, passCount) / rateDelta;
        }

        private struct PassSearch
        {
            public int StartPass;
            private bool _measured;
            private double _largestRejected;
            private double _smallestAccepted;
            private int _selected;

            public int Select(Jpeg2000EncodedBlock block, double threshold)
            {
                // Inside this interval every slope comparison follows the same path.
                if (_measured && threshold - _largestRejected >= DoubleMachineEpsilon &&
                    threshold - _smallestAccepted < DoubleMachineEpsilon)
                {
                    return _selected;
                }

                _largestRejected = double.NegativeInfinity;
                _smallestAccepted = double.PositiveInfinity;
                var count = StartPass;
                for (var pass = count + 1; pass <= block.PassCount && pass <= block.PassLengths.Length; pass++)
                {
                    var slope = GetPassSlope(block, count, pass);
                    if (threshold - slope < DoubleMachineEpsilon)
                    {
                        count = pass;
                        if (slope < _smallestAccepted) { _smallestAccepted = slope; }
                    }
                    else if (slope > _largestRejected)
                    {
                        _largestRejected = slope;
                    }
                }
                _measured = true;
                return _selected = count;
            }
        }

        private static double GetPassSlope(Jpeg2000EncodedBlock block, int basePassCount, int passCount)
        {
            if (passCount <= 0 || passCount > block.PassLengths.Length || passCount > block.PassDistortions.Length)
            {
                return 0.0;
            }

            var previousRate = basePassCount <= 0 ? 0 : block.PassLengths[Math.Min(basePassCount, block.PassLengths.Length) - 1];
            var nextRate = block.PassLengths[passCount - 1];
            var rateDelta = nextRate - previousRate;
            if (rateDelta <= 0)
            {
                var distortionDelta = GetDistortionDelta(block, basePassCount, passCount);
                return distortionDelta != 0.0 ? double.MaxValue : 0.0;
            }

            return GetDistortionDelta(block, basePassCount, passCount) / rateDelta;
        }

        private static double GetDistortionDelta(Jpeg2000EncodedBlock block, int basePassCount, int passCount)
        {
            var previousDistortion = basePassCount <= 0 ? 0.0 : block.PassDistortions[Math.Min(basePassCount, block.PassDistortions.Length) - 1];
            var nextDistortion = block.PassDistortions[passCount - 1];
            return nextDistortion - previousDistortion;
        }

        private static int[] ReadSamples(byte[] frame, int bitsAllocated, int bitsStored, bool isSigned, bool encodeSignedAsUnsigned)
        {
            var bytesPerSample = bitsAllocated / 8;
            var samples = new int[frame.Length / bytesPerSample];
            var signBit = 1 << (bitsStored - 1);
            var mask = (1 << bitsStored) - 1;
            for (var i = 0; i < samples.Length; i++)
            {
                var offset = i * bytesPerSample;
                var value = bytesPerSample == 1 ? frame[offset] : frame[offset] | (frame[offset + 1] << 8);
                value &= mask;
                if (isSigned && !encodeSignedAsUnsigned && (value & signBit) != 0)
                {
                    value -= 1 << bitsStored;
                }

                samples[i] = value;
            }

            return samples;
        }

        private static int[][] ReadComponentSamples(byte[] frame, int samplesPerPixel, int bitsAllocated, int bitsStored, bool isSigned, bool encodeSignedAsUnsigned)
        {
            if (samplesPerPixel == 1)
            {
                return new[] { ReadSamples(frame, bitsAllocated, bitsStored, isSigned, encodeSignedAsUnsigned) };
            }

            var bytesPerSample = bitsAllocated / 8;
            var pixelStride = bytesPerSample * samplesPerPixel;
            var pixelCount = frame.Length / pixelStride;
            var mask = (1 << bitsStored) - 1;
            // Toggling and subtracting the stored sign bit sign-extends signed samples.
            var signBit = isSigned && !encodeSignedAsUnsigned ? 1 << (bitsStored - 1) : 0;
            var components = new int[samplesPerPixel][];
            for (var component = 0; component < components.Length; component++)
            {
                var samples = new int[pixelCount];
                var offset = component * bytesPerSample;
                if (bytesPerSample == 1)
                {
                    for (var pixel = 0; pixel < pixelCount; pixel++, offset += pixelStride)
                    {
                        samples[pixel] = ((frame[offset] & mask) ^ signBit) - signBit;
                    }
                }
                else
                {
                    for (var pixel = 0; pixel < pixelCount; pixel++, offset += pixelStride)
                    {
                        var value = frame[offset] | (frame[offset + 1] << 8);
                        samples[pixel] = ((value & mask) ^ signBit) - signBit;
                    }
                }

                components[component] = samples;
            }

            return components;
        }

        private static void ApplyForwardLevelShift(int[][] components, int precision, bool isSigned)
        {
            if (isSigned)
            {
                return;
            }

            var shift = 1 << (precision - 1);
            foreach (var component in components)
            {
                for (var i = 0; i < component.Length; i++)
                {
                    component[i] -= shift;
                }
            }
        }

        private static void ApplyForwardRct(int[][] components)
        {
            for (var i = 0; i < components[0].Length; i++)
            {
                var r = components[0][i];
                var g = components[1][i];
                var b = components[2][i];
                var y = (r + (2 * g) + b) >> 2;
                components[0][i] = y;
                components[1][i] = b - g;
                components[2][i] = r - g;
            }
        }

        private static void ApplyForwardIct(float[][] components, int pixelCount)
        {
            for (var i = 0; i < pixelCount; i++)
            {
                var r = components[0][i];
                var g = components[1][i];
                var b = components[2][i];
                components[0][i] = (0.299f * r) + (0.587f * g) + (0.114f * b);
                components[1][i] = (-0.16875f * r) - (0.331260f * g) + (0.5f * b);
                components[2][i] = (0.5f * r) - (0.418690f * g) - (0.081310f * b);
            }
        }

        private static double ResolveMctNorm(int componentIndex, double[]? mctNorms)
        {
            return mctNorms != null && componentIndex >= 0 && componentIndex < mctNorms.Length
                ? mctNorms[componentIndex]
                : 1.0;
        }

        private static double[] ReversibleMctNorms()
        {
            return new[] { 1.732, .8292, .8292 };
        }

        private static double[] IrreversibleMctNorms()
        {
            return new[] { 1.732, 1.805, 1.573 };
        }

        private static byte[] CreateCodingStylePayload(bool irreversible, Jpeg2000ProgressionOrder progressionOrder, int layerCount, bool usesMultipleComponentTransform)
        {
            return Jpeg2000MarkerPayloadBuilder.CreateCodingStyle(
                progressionOrder,
                layerCount,
                usesMultipleComponentTransform,
                DefaultLevels,
                codeBlockStyle: 0,
                transformation: (byte)(irreversible ? 0 : 1));
        }

        private static int RoundToEven(double value)
        {
            return (int)Math.Round(value, MidpointRounding.ToEven);
        }

        private static int RoundToEven(float value)
        {
            return (int)Math.Round(value, MidpointRounding.ToEven);
        }

        private static byte[] CreateCommentPayload()
        {
            var text = System.Text.Encoding.ASCII.GetBytes("Created by OpenJPEG version 2.5.4");
            var payload = new byte[text.Length + 2];
            payload[1] = 1;
            Buffer.BlockCopy(text, 0, payload, 2, text.Length);
            return payload;
        }

    }
}

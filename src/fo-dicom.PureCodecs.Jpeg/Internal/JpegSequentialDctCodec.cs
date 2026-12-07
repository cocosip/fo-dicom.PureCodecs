using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegSequentialDctCodec
    {
        private static readonly byte[] MagnitudeCategories = CreateMagnitudeCategories();
        private const ulong BitPositionMultiplier = 0x03F79D71B4CB0A89UL;
        private static readonly byte[] BitPositions = CreateBitPositions();
        private const int CachedMagnitude = 1024;
        private static readonly int[] PackedMagnitudes = CreatePackedMagnitudes();
        private static readonly JpegHuffmanTable?[] RecentDecodeTables = new JpegHuffmanTable?[8];

        private static readonly int[] LuminanceQuantization =
        {
            16, 11, 10, 16, 24, 40, 51, 61,
            12, 12, 14, 19, 26, 58, 60, 55,
            14, 13, 16, 24, 40, 57, 69, 56,
            14, 17, 22, 29, 51, 87, 80, 62,
            18, 22, 37, 56, 68, 109, 103, 77,
            24, 35, 55, 64, 81, 104, 113, 92,
            49, 64, 78, 87, 103, 121, 120, 101,
            72, 92, 95, 98, 112, 100, 103, 99,
        };

        private static readonly int[] ChrominanceQuantization =
        {
            17, 18, 24, 47, 99, 99, 99, 99,
            18, 21, 26, 66, 99, 99, 99, 99,
            24, 26, 56, 99, 99, 99, 99, 99,
            47, 66, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
        };

        private readonly JpegSequentialProcess _process;
        private delegate void EntropyBlockVisitor(int table, ReadOnlySpan<int> symbols);

        public JpegSequentialDctCodec(JpegSequentialProcess process)
        {
            _process = process;
        }

        public byte[] Encode(byte[] samples, int width, int height, int quality)
        {
            return Encode(samples, width, height, componentCount: 1, quality);
        }

        public byte[] Encode(
            byte[] samples,
            int width,
            int height,
            int componentCount,
            int quality,
            bool useYbrFull422 = false,
            int smoothingFactor = 0)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            return smoothingFactor == 0
                ? EncodeSamples(samples, width, height, componentCount, samplePrecision: 8, quality, useYbrFull422)
                : Encode(JpegSamplePacking.WidenSamples(samples), width, height, componentCount, samplePrecision: 8, quality, useYbrFull422, smoothingFactor);
        }

        public byte[] Encode12Bit(ushort[] samples, int width, int height, int quality)
        {
            return Encode12Bit(samples, width, height, componentCount: 1, quality);
        }

        public byte[] Encode12Bit(
            ushort[] samples,
            int width,
            int height,
            int componentCount,
            int quality,
            bool useYbrFull422 = false,
            int smoothingFactor = 0)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            return Encode(JpegSamplePacking.WidenSamples(samples), width, height, componentCount, samplePrecision: 12, quality, useYbrFull422, smoothingFactor);
        }

        private byte[] Encode(
            int[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int quality,
            bool useYbrFull422,
            int smoothingFactor)
        {
            ValidateEncodeInput(samples.Length, width, height, componentCount, samplePrecision, useYbrFull422);
            if (smoothingFactor != 0)
            {
                samples = ApplySmoothing(samples, width, height, componentCount, samplePrecision, smoothingFactor);
            }

            return EncodeSamples(samples, width, height, componentCount, samplePrecision, quality, useYbrFull422);
        }

        private void ValidateEncodeInput(int sampleCount, int width, int height, int componentCount, int samplePrecision,
            bool useYbrFull422)
        {
            ValidateDimensions(width, height);
            ValidateComponentCount(componentCount);
            ValidateSamplePrecision(samplePrecision);
            if (useYbrFull422 && componentCount != 3)
            {
                throw CreateException("JPEG YBR_FULL_422 encoding requires three components.");
            }

            if (sampleCount != width * height * componentCount)
            {
                throw CreateException($"JPEG sequential sample count {sampleCount} does not match dimensions {width}x{height}x{componentCount}.");
            }
        }

        private byte[] EncodeSamples<T>(T[] samples, int width, int height, int componentCount, int samplePrecision, int quality,
            bool useYbrFull422) where T : struct
        {
            ValidateEncodeInput(samples.Length, width, height, componentCount, samplePrecision, useYbrFull422);
            var quantizationTables = CreateQuantizationTables(componentCount, quality);
            var mcuWidth = useYbrFull422 ? 16 : 8;
            var blocksPerMcu = useYbrFull422 ? 4 : componentCount;
            var symbolCapacity = (long)DivideRoundUp(width, mcuWidth) * DivideRoundUp(height, 8)
                * blocksPerMcu * (JpegBlock8x8.CoefficientCount + 1);
            const int MaximumCachedSymbols = 512 * 1024;
            var cachedSymbols = samplePrecision != 8 && symbolCapacity <= MaximumCachedSymbols
                ? ArrayPool<int>.Shared.Rent((int)symbolCapacity) : null;
            try
            {
                CreateHuffmanTables(samples, width, height, componentCount, samplePrecision, quantizationTables, useYbrFull422,
                    cachedSymbols, out var dcTables, out var acTables, out var initialCapacity);

                var writer = new JpegMarkerWriter(initialCapacity);
                writer.WriteStandalone(JpegMarker.SOI);
                writer.WriteSegment(JpegMarker.APP0, CreateJfifPayload());
                for (var table = 0; table < quantizationTables.Length; table++)
                {
                    writer.WriteSegment(JpegMarker.DQT, CreateQuantizationPayload(table, quantizationTables[table]));
                }

                writer.WriteSegment(samplePrecision == 8 ? JpegMarker.SOF0 : JpegMarker.SOF1,
                    CreateStartOfFramePayload(width, height, componentCount, samplePrecision, useYbrFull422));
                for (var table = 0; table < dcTables.Length; table++)
                {
                    writer.WriteSegment(JpegMarker.DHT, dcTables[table].CreateDhtPayload(tableClass: 0, tableId: table));
                    writer.WriteSegment(JpegMarker.DHT, acTables[table].CreateDhtPayload(tableClass: 1, tableId: table));
                }

                writer.WriteSegment(JpegMarker.SOS, CreateStartOfScanPayload(componentCount));
                var entropyWriter = writer.CreateEntropyWriter();
                EncodeScan(entropyWriter, samples, width, height, componentCount, samplePrecision, quantizationTables,
                    dcTables, acTables, useYbrFull422, cachedSymbols);
                entropyWriter.Flush();
                writer.WriteStandalone(JpegMarker.EOI);
                return writer.ToArray();
            }
            finally
            {
                if (cachedSymbols != null)
                {
                    ArrayPool<int>.Shared.Return(cachedSymbols);
                }
            }
        }

        public byte[] Decode(byte[] jpegFrame, int expectedWidth, int expectedHeight)
        {
            return Decode(jpegFrame, expectedWidth, expectedHeight, expectedComponentCount: 1);
        }

        public byte[] Decode(byte[] jpegFrame, int expectedWidth, int expectedHeight, int expectedComponentCount)
        {
            return Decode(jpegFrame, expectedWidth, expectedHeight, expectedComponentCount, out _);
        }

        internal byte[] Decode(byte[] jpegFrame, int expectedWidth, int expectedHeight, int expectedComponentCount, out bool jfifColor,
            bool convertToRgb = false, bool taggedYbr = false)
        {
            var frame = ParseExpectedFrame(jpegFrame, expectedWidth, expectedHeight, expectedComponentCount, expectedSamplePrecision: 8, out jfifColor);
            var planes = DecodeScans(frame, out var maxHorizontal, out var maxVertical);
            var sampleCount = expectedWidth * expectedHeight * expectedComponentCount;
            try
            {
                if (planes.Length == 1)
                {
                    return planes[0].ByteOutput!;
                }

                var output = new byte[sampleCount];
                if (convertToRgb && (jfifColor || taggedYbr))
                {
                    if (HasHorizontalChromaSampling(planes, maxHorizontal, maxVertical))
                    {
                        InterleaveRgb422(planes[0].Samples, planes[1].Samples, planes[2].Samples, expectedWidth,
                            expectedHeight, planes[1].Width, output);
                    }
                    else if (planes[0].HasFullSampling(maxHorizontal, maxVertical)
                        && planes[1].HasFullSampling(maxHorizontal, maxVertical)
                        && planes[2].HasFullSampling(maxHorizontal, maxVertical))
                    {
                        InterleaveRgb444(planes[0].Samples, planes[1].Samples, planes[2].Samples, output);
                    }
                    else
                    {
                        InterleaveSamples(planes, expectedWidth, expectedHeight, maxHorizontal, maxVertical, new RgbOutput(output));
                    }
                }
                else
                {
                    InterleaveSamples(planes, expectedWidth, expectedHeight, maxHorizontal, maxVertical, new ByteOutput(output));
                }

                return output;
            }
            finally
            {
                ReturnPlanes(planes);
            }
        }

        public ushort[] Decode12Bit(byte[] jpegFrame, int expectedWidth, int expectedHeight)
        {
            return Decode12Bit(jpegFrame, expectedWidth, expectedHeight, expectedComponentCount: 1);
        }

        internal byte[] Decode12BitMonochromeBytes(byte[] jpegFrame, int width, int height)
        {
            var frame = ParseExpectedFrame(jpegFrame, width, height, 1, 12, out _);
            var planes = DecodeScans(frame, out _, out _, littleEndianWords: true);
            var output = planes[0].ByteOutput!;
            ReturnPlanes(planes);
            return output;
        }

        public ushort[] Decode12Bit(byte[] jpegFrame, int expectedWidth, int expectedHeight, int expectedComponentCount)
        {
            return Decode12Bit(jpegFrame, expectedWidth, expectedHeight, expectedComponentCount, out _);
        }

        internal ushort[] Decode12Bit(byte[] jpegFrame, int expectedWidth, int expectedHeight, int expectedComponentCount, out bool jfifColor)
        {
            var frame = ParseExpectedFrame(jpegFrame, expectedWidth, expectedHeight, expectedComponentCount, expectedSamplePrecision: 12, out jfifColor);
            var planes = DecodeScans(frame, out var maxHorizontal, out var maxVertical);
            try
            {
                var sampleCount = expectedWidth * expectedHeight * expectedComponentCount;
                if (planes.Length == 1)
                {
                    return planes[0].WideOutput!;
                }

                var output = new ushort[sampleCount];
                InterleaveSamples(planes, expectedWidth, expectedHeight, maxHorizontal, maxVertical, new WideOutput(output));
                return output;
            }
            finally
            {
                ReturnPlanes(planes);
            }
        }

        private ParsedSequentialFrame ParseExpectedFrame(byte[] jpegFrame, int expectedWidth, int expectedHeight, int expectedComponentCount,
            int expectedSamplePrecision, out bool jfifColor)
        {
            if (jpegFrame == null)
            {
                throw new ArgumentNullException(nameof(jpegFrame));
            }

            ValidateDimensions(expectedWidth, expectedHeight);
            ValidateComponentCount(expectedComponentCount);
            ValidateSamplePrecision(expectedSamplePrecision);
            var parsed = ParseFrame(jpegFrame, expectedSamplePrecision, out jfifColor);
            if (parsed.Width != expectedWidth || parsed.Height != expectedHeight || parsed.ComponentCount != expectedComponentCount)
            {
                throw CreateException("JPEG sequential frame shape does not match expected pixel data.");
            }

            return parsed;
        }

        private static void CreateHuffmanTables<T>(
            T[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            JpegQuantizationTable[] quantizationTables,
            bool useYbrFull422,
            int[]? cachedSymbols,
            out JpegHuffmanTable[] dcTables,
            out JpegHuffmanTable[] acTables, out int initialCapacity) where T : struct
        {
            var tableCount = componentCount == 3 ? 2 : 1;
            dcTables = new JpegHuffmanTable[tableCount];
            acTables = new JpegHuffmanTable[tableCount];
            if (samplePrecision == 8)
            {
                dcTables[0] = JpegStandardHuffmanTables.DcLuminance;
                acTables[0] = JpegStandardHuffmanTables.AcLuminance;
                if (tableCount == 2)
                {
                    dcTables[1] = JpegStandardHuffmanTables.DcChrominance;
                    acTables[1] = JpegStandardHuffmanTables.AcChrominance;
                }
                initialCapacity = Math.Min(16 * 1024 * 1024, 1024 + samples.Length / 4);
                return;
            }
            var dcFrequencies = new int[tableCount][];
            var acFrequencies = new int[tableCount][];
            for (var table = 0; table < tableCount; table++)
            {
                dcFrequencies[table] = new int[256];
                acFrequencies[table] = new int[256];
            }

            VisitEntropyBlocks(samples, width, height, componentCount, samplePrecision, quantizationTables, useYbrFull422,
                cachedSymbols, replay: false, (table, symbols) =>
            {
                dcFrequencies[table][symbols[0] & 0xFF]++;
                var frequencies = acFrequencies[table];
                for (var index = 1; index < symbols.Length; index++)
                {
                    frequencies[symbols[index] & 0xFF]++;
                }
            });

            long entropyBits = 0;
            for (var table = 0; table < tableCount; table++)
            {
                dcTables[table] = JpegHuffmanTable.CreateOptimal(dcFrequencies[table]);
                acTables[table] = JpegHuffmanTable.CreateOptimal(acFrequencies[table]);
                entropyBits += dcTables[table].CountSequentialBits(dcFrequencies[table], ac: false);
                entropyBits += acTables[table].CountSequentialBits(acFrequencies[table], ac: true);
            }

            // Leave room for marker segments and stuffed entropy bytes.
            var entropyBytes = (entropyBits + 7) / 8;
            initialCapacity = (int)Math.Min(16L * 1024 * 1024, entropyBytes + entropyBytes / 32 + 1024);
        }

        private static void EncodeScan<T>(
            JpegEntropyBitWriter bitWriter,
            T[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            JpegQuantizationTable[] quantizationTables,
            JpegHuffmanTable[] dcTables,
            JpegHuffmanTable[] acTables,
            bool useYbrFull422,
            int[]? cachedSymbols) where T : struct
        {
            VisitEntropyBlocks(samples, width, height, componentCount, samplePrecision, quantizationTables, useYbrFull422,
                cachedSymbols, replay: true, (table, symbols) =>
            {
                bitWriter.WriteSequentialBlock(symbols, dcTables[table], acTables[table]);
            });
        }

        private static void VisitEntropyBlocks<T>(
            T[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            JpegQuantizationTable[] quantizationTables,
            bool useYbrFull422,
            int[]? cachedSymbols,
            bool replay,
            EntropyBlockVisitor visitor) where T : struct
        {
            var mcuWidth = useYbrFull422 ? 16 : 8;
            var dctWorkspace = new int[JpegBlock8x8.CoefficientCount];
            var dctScratch = new int[JpegBlock8x8.CoefficientCount];
            var scalarDctWorkspace = new long[JpegBlock8x8.CoefficientCount];
            var zigzag = new int[JpegBlock8x8.CoefficientCount];
            var symbols = new int[JpegBlock8x8.CoefficientCount];
            var previousDc = new int[componentCount];
            var transposedColor = typeof(T) == typeof(byte) && componentCount == 3 && Vector.IsHardwareAccelerated
                && (Vector<int>.Count == 4 || Vector<int>.Count == 8);
            var offset = 0;
            for (var blockY = 0; blockY < height; blockY += 8)
            {
                for (var blockX = 0; blockX < width; blockX += mcuWidth)
                {
                    for (var component = 0; component < componentCount; component++)
                    {
                        var horizontalBlocks = useYbrFull422 && component == 0 ? 2 : 1;
                        for (var horizontalBlock = 0; horizontalBlock < horizontalBlocks; horizontalBlock++)
                        {
                            var table = GetComponentTableId(component, componentCount);
                            if (cachedSymbols != null && replay)
                            {
                                var cachedLength = cachedSymbols[offset++];
                                visitor(table, cachedSymbols.AsSpan(offset, cachedLength));
                                offset += cachedLength;
                                continue;
                            }

                            var subsample = useYbrFull422 && component > 0;
                            var sourceX = blockX + horizontalBlock * 8;
                            var readTransposed = transposedColor && sourceX + (subsample ? 16 : 8) <= width && blockY + 8 <= height;
                            JpegNativeIntegerDct.Result transform;
                            if (typeof(T) == typeof(byte) && componentCount == 1 && sourceX + 8 <= width && blockY + 8 <= height
                                && TryReadConstantMonochromeBlock((byte[])(object)samples, width, sourceX, blockY, out var dc))
                            {
                                dctWorkspace[0] = dc;
                                transform = JpegNativeIntegerDct.Result.Constant;
                            }
                            else
                            {
                                if (readTransposed)
                                {
                                    ReadTransposedColorBlock((byte[])(object)samples, width, component, sourceX, blockY, subsample, dctScratch);
                                }
                                else if (subsample)
                                {
                                    ReadSubsampledChromaBlock(samples, width, height, componentCount, component, blockX / 2, blockY, samplePrecision, dctWorkspace);
                                }
                                else
                                {
                                    ReadSampleBlock(samples, width, height, componentCount, component, sourceX, blockY, samplePrecision, dctWorkspace);
                                }
                                transform = JpegNativeIntegerDct.ForwardSamples(dctWorkspace, dctScratch, scalarDctWorkspace, samplePrecision,
                                    samplesInRange: typeof(T) == typeof(byte), inputIsTransposed: readTransposed);
                            }
                            var quantization = quantizationTables[table];
                            var length = 1;
                            ulong nonzero = 0;
                            var values = zigzag;
                            if (transform == JpegNativeIntegerDct.Result.Constant)
                            {
                                zigzag[0] = quantization.QuantizeNativeDc(dctWorkspace[0]);
                                length = 1;
                            }
                            else if (transform == JpegNativeIntegerDct.Result.Vectorized
                                && quantization.TryQuantizeNativeVectors(dctWorkspace, dctScratch, out nonzero))
                            {
                                values = dctScratch;
                            }
                            else
                            {
                                length = quantization.QuantizeNativeToZigZag(dctWorkspace, zigzag);
                            }

                            // A wholly padded MCU block repeats the preceding DC without AC terms.
                            if (sourceX >= width)
                            {
                                zigzag[0] = previousDc[component];
                                length = 1;
                                values = zigzag;
                            }
                            var difference = values[0] - previousDc[component];
                            previousDc[component] = values[0];
                            var symbolBuffer = cachedSymbols == null ? symbols.AsSpan() : cachedSymbols.AsSpan(offset + 1, 64);
                            var count = values == dctScratch
                                ? CollectSparseEntropySymbols(values, nonzero & ~1UL, difference, symbolBuffer)
                                : CollectEntropySymbols(values, length, difference, symbolBuffer);

                            if (cachedSymbols != null)
                            {
                                cachedSymbols[offset] = count;
                                offset += count + 1;
                            }

                            visitor(table, symbolBuffer.Slice(0, count));
                        }
                    }
                }
            }
        }

        private static int CollectSparseEntropySymbols(int[] values, ulong nonzero, int dcDifference, Span<int> symbols)
        {
            symbols[0] = PackMagnitude(dcDifference);
            var count = 1;
            var previous = 0;
            var order = JpegZigZag.CoefficientOrder;
            while (nonzero != 0)
            {
                var remaining = nonzero & (nonzero - 1);
                var isolated = nonzero ^ remaining;
                var position = BitPositions[unchecked(isolated * BitPositionMultiplier) >> 58];
                var run = position - previous - 1;
                while (run >= 16)
                {
                    symbols[count++] = 0xF0;
                    run -= 16;
                }

                symbols[count++] = PackMagnitude(values[order[position]]) | (run << 4);
                previous = position;
                nonzero = remaining;
            }

            if (previous < 63)
            {
                symbols[count++] = 0;
            }

            return count;
        }

        private static byte[] CreateBitPositions()
        {
            var positions = new byte[64];
            for (var index = 0; index < positions.Length; index++)
            {
                positions[unchecked((1UL << index) * BitPositionMultiplier) >> 58] = (byte)index;
            }
            return positions;
        }

        private static int CollectEntropySymbols(int[] values, int length, int dcDifference, Span<int> symbols)
        {
            symbols[0] = PackMagnitude(dcDifference);
            var count = 1;
            var zeroRun = 0;
            for (var index = 1; index < length; index++)
            {
                var value = values[index];
                if (value == 0)
                {
                    zeroRun++;
                    continue;
                }

                while (zeroRun > 15)
                {
                    symbols[count++] = 0xF0;
                    zeroRun -= 16;
                }

                symbols[count++] = PackMagnitude(value) | (zeroRun << 4);
                zeroRun = 0;
            }

            if (length < JpegBlock8x8.CoefficientCount)
            {
                symbols[count++] = 0;
            }

            return count;
        }

        private static ComponentPlane[] DecodeScans(ParsedSequentialFrame frame, out int maxHorizontal, out int maxVertical, bool littleEndianWords = false)
        {
            maxHorizontal = 1;
            maxVertical = 1;
            foreach (var component in frame.Frame.Components)
            {
                maxHorizontal = Math.Max(maxHorizontal, component.HorizontalSamplingFactor);
                maxVertical = Math.Max(maxVertical, component.VerticalSamplingFactor);
            }

            var componentPlanes = new ComponentPlane[frame.Frame.Components.Length];
            try
            {
                for (var index = 0; index < componentPlanes.Length; index++)
                {
                    var component = frame.Frame.Components[index];
                    var width = DivideRoundUp(frame.Width * component.HorizontalSamplingFactor, maxHorizontal);
                    var height = DivideRoundUp(frame.Height * component.VerticalSamplingFactor, maxVertical);
                    componentPlanes[index] = new ComponentPlane(component, width, height, frame.Frame.SamplePrecision,
                        componentPlanes.Length == 1, littleEndianWords);
                }

                foreach (var scan in frame.Scans)
                {
                    DecodeScan(scan, frame, componentPlanes, maxHorizontal, maxVertical);
                }

                return componentPlanes;
            }
            catch
            {
                ReturnPlanes(componentPlanes);
                throw;
            }
        }

        private static void ReturnPlanes(ComponentPlane[] planes)
        {
            foreach (var plane in planes)
            {
                if (plane != null)
                {
                    ArrayPool<int>.Shared.Return(plane.Samples);
                }
            }
        }

        private static void InterleaveSamples<TOutput>(ComponentPlane[] componentPlanes, int width, int height,
            int maxHorizontal, int maxVertical, TOutput output) where TOutput : struct, IColorOutput
        {
            var first = componentPlanes[0];
            var second = componentPlanes[1];
            var third = componentPlanes[2];
            var destination = 0;
            if (first.HasFullSampling(maxHorizontal, maxVertical)
                && second.HasFullSampling(maxHorizontal, maxVertical)
                && third.HasFullSampling(maxHorizontal, maxVertical))
            {
                var firstSamples = first.Samples;
                var secondSamples = second.Samples;
                var thirdSamples = third.Samples;
                var pixels = width * height;
                for (var index = 0; index < pixels; index++)
                {
                    output.Write(destination, firstSamples[index], secondSamples[index], thirdSamples[index]);
                    destination += 3;
                }

                return;
            }

            if (HasHorizontalChromaSampling(componentPlanes, maxHorizontal, maxVertical))
            {
                Interleave422(first.Samples, second.Samples, third.Samples, width, height, second.Width, output);
                return;
            }

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    output.Write(destination, first.GetUpsampledSample(x, y, maxHorizontal, maxVertical),
                        second.GetUpsampledSample(x, y, maxHorizontal, maxVertical), third.GetUpsampledSample(x, y, maxHorizontal, maxVertical));
                    destination += 3;
                }
            }

        }

        private static bool HasHorizontalChromaSampling(ComponentPlane[] planes, int maxHorizontal, int maxVertical) =>
            planes[0].HasFullSampling(maxHorizontal, maxVertical)
            && planes[1].HasFilteredHorizontalSampling(maxHorizontal, maxVertical)
            && planes[2].HasFilteredHorizontalSampling(maxHorizontal, maxVertical);

        private static void InterleaveRgb444(int[] luminance, int[] blue, int[] red, byte[] output)
        {
            var pixels = output.Length / 3;
            var index = 0;
            if (CanVectorizeRgb)
            {
                for (; index <= pixels - Vector<int>.Count; index += Vector<int>.Count)
                {
                    var center = new Vector<int>(128);
                    WriteRgbVector(new Vector<int>(luminance, index), new Vector<int>(blue, index) - center,
                        new Vector<int>(red, index) - center, output, index * 3);
                }
            }

            for (; index + 1 < pixels; index += 2)
            {
                var rgb = JpegColorConverter.PackRgbPair(luminance[index], (blue[index] << 8) | red[index],
                    luminance[index + 1], (blue[index + 1] << 8) | red[index + 1]);
                WriteRgbPair(rgb, output, index * 3);
            }

            if (index < pixels)
            {
                JpegColorConverter.WriteRgb(luminance[index], (blue[index] << 8) | red[index], output, index * 3);
            }
        }

        private static void InterleaveRgb422(int[] luminance, int[] blue, int[] red, int width, int height, int chromaWidth, byte[] output)
        {
            var destination = 0;
            for (var y = 0; y < height; y++)
            {
                var luma = y * width;
                var start = y * chromaWidth;
                var last = start + chromaWidth - 1;
                JpegColorConverter.WriteRgb(luminance[luma++], (blue[start] << 8) | red[start], output, destination);
                destination += 3;
                var chroma = start;
                if (CanVectorizeRgb)
                {
                    var lanes = Vector<int>.Count;
                    for (; chroma <= last - lanes; chroma += lanes)
                    {
                        InterpolateChroma(blue, chroma, out var firstBlue, out var secondBlue);
                        InterpolateChroma(red, chroma, out var firstRed, out var secondRed);
                        WriteRgbVector(new Vector<int>(luminance, luma), firstBlue, firstRed, output, destination);
                        WriteRgbVector(new Vector<int>(luminance, luma + lanes), secondBlue, secondRed, output, destination + 3 * lanes);
                        luma += 2 * lanes;
                        destination += 6 * lanes;
                    }
                }

                var current = (blue[chroma] << 16) | red[chroma];
                for (; chroma < last; chroma++)
                {
                    var next = (blue[chroma + 1] << 16) | red[chroma + 1];
                    var first = RoundedChromaIndex(3 * current + next + 0x20002);
                    var second = RoundedChromaIndex(3 * next + current + 0x10001);
                    var rgb = JpegColorConverter.PackRgbPair(luminance[luma], first, luminance[luma + 1], second);
                    WriteRgbPair(rgb, output, destination);
                    current = next;
                    luma += 2;
                    destination += 6;
                }

                if ((width & 1) == 0)
                {
                    JpegColorConverter.WriteRgb(luminance[luma], ((current >> 8) & 0xFF00) | (current & 255), output, destination);
                    destination += 3;
                }
            }
        }

        private static bool CanVectorizeRgb => Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian
            && (Vector<int>.Count == 4 || Vector<int>.Count == 8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void InterpolateChroma(int[] samples, int offset, out Vector<int> first, out Vector<int> second)
        {
            // The low and high halfwords hold 3a+b+2 and a+3b+1; neither sum reaches 1024.
            var pairs = new Vector<int>(samples, offset) * new Vector<int>(0x10003)
                + new Vector<int>(samples, offset + 1) * new Vector<int>(0x30001) + new Vector<int>(0x10002);
            Vector.Widen(Vector.AsVectorInt16(pairs & new Vector<int>(0x03FC03FC)), out var low, out var high);
            first = CenterInterpolatedChroma(low);
            second = CenterInterpolatedChroma(high);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<int> CenterInterpolatedChroma(Vector<int> weighted)
        {
            // The low float bits count in units of four at this exponent. The input is
            // already a multiple of four, so this yields (weighted >> 2) - 128 exactly.
            const float bias = 50331648f;
            return Vector.AsVectorInt32(Vector.ConvertToSingle(weighted) + new Vector<float>(bias - 4 * 128))
                - new Vector<int>(0x4C400000);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteRgbVector(Vector<int> luminance, Vector<int> cb, Vector<int> cr, byte[] output, int offset)
        {
            Vector<int> rgb;
            if (Vector.EqualsAll(cb | cr, Vector<int>.Zero))
            {
                rgb = luminance * new Vector<int>(0x010101);
            }
            else
            {
                var rounding = new JpegDct.FixedPointRounding(16);
                var maximum = new Vector<int>(255);
                var r = Vector.Min(Vector.Max(luminance + rounding.Apply(cr * new Vector<int>(91881)), Vector<int>.Zero), maximum);
                var g = Vector.Min(Vector.Max(luminance + rounding.Apply(cb * new Vector<int>(-22554) + cr * new Vector<int>(-46802)), Vector<int>.Zero), maximum);
                var b = Vector.Min(Vector.Max(luminance + rounding.Apply(cb * new Vector<int>(116130)), Vector<int>.Zero), maximum);
                rgb = r | (g * new Vector<int>(256)) | (b * new Vector<int>(65536));
            }

            var pairs = Vector.AsVectorUInt64(rgb);
            WriteFourRgb(pairs[0], pairs[1], output.AsSpan(offset, 12));
            if (Vector<int>.Count == 8)
            {
                WriteFourRgb(pairs[2], pairs[3], output.AsSpan(offset + 12, 12));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteFourRgb(ulong first, ulong second, Span<byte> output)
        {
            var low = (first & 0xFFFFFF) | ((first >> 8) & 0xFFFFFF000000UL) | (second << 48);
            var high = ((uint)second >> 16) | ((uint)(second >> 32) << 8);
            BinaryPrimitives.WriteUInt64LittleEndian(output, low);
            BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(8), high);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteRgbPair(ulong rgb, byte[] output, int offset)
        {
            var pair = output.AsSpan(offset, 6);
            BinaryPrimitives.WriteUInt32LittleEndian(pair, (uint)rgb);
            BinaryPrimitives.WriteUInt16LittleEndian(pair.Slice(4), (ushort)(rgb >> 32));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int RoundedChromaIndex(int weightedChroma) => ((weightedChroma >> 10) & 0xFF00) | ((weightedChroma >> 2) & 255);

        private static void Interleave422<TOutput>(int[] luminance, int[] blue, int[] red, int width, int height, int chromaWidth,
            TOutput output) where TOutput : struct, IColorOutput
        {
            var destination = 0;
            for (var y = 0; y < height; y++)
            {
                var luma = y * width;
                var chromaStart = y * chromaWidth;
                var chromaEnd = chromaStart + chromaWidth - 1;
                var previousBlue = blue[chromaStart];
                var previousRed = red[chromaStart];
                var currentBlue = previousBlue;
                var currentRed = previousRed;
                for (var chroma = chromaStart + 1; chroma <= chromaEnd; chroma++)
                {
                    var weightedBlue = 3 * currentBlue;
                    var weightedRed = 3 * currentRed;
                    output.Write(destination, luminance[luma++], (weightedBlue + previousBlue + 1) >> 2, (weightedRed + previousRed + 1) >> 2);
                    destination += 3;
                    previousBlue = currentBlue;
                    previousRed = currentRed;
                    currentBlue = blue[chroma];
                    currentRed = red[chroma];
                    output.Write(destination, luminance[luma++], (weightedBlue + currentBlue + 2) >> 2, (weightedRed + currentRed + 2) >> 2);
                    destination += 3;
                }

                output.Write(destination, luminance[luma++], (3 * currentBlue + previousBlue + 1) >> 2,
                    (3 * currentRed + previousRed + 1) >> 2);
                destination += 3;
                if ((width & 1) == 0)
                {
                    output.Write(destination, luminance[luma], currentBlue, currentRed);
                    destination += 3;
                }
            }
        }

        private interface IColorOutput
        {
            void Write(int offset, int first, int second, int third);
        }

        private readonly struct ByteOutput(byte[] data) : IColorOutput
        {
            public void Write(int offset, int first, int second, int third)
            {
                data[offset] = (byte)first;
                data[offset + 1] = (byte)second;
                data[offset + 2] = (byte)third;
            }
        }

        private readonly struct RgbOutput(byte[] data) : IColorOutput
        {
            public void Write(int offset, int first, int second, int third) =>
                JpegColorConverter.WriteRgb((byte)first, (byte)second, (byte)third, data, offset);
        }

        private readonly struct WideOutput(ushort[] data) : IColorOutput
        {
            public void Write(int offset, int first, int second, int third)
            {
                data[offset] = (ushort)first;
                data[offset + 1] = (ushort)second;
                data[offset + 2] = (ushort)third;
            }
        }

        private static void DecodeScan(
            ParsedSequentialScan scan,
            ParsedSequentialFrame frame,
            ComponentPlane[] componentPlanes,
            int maxHorizontal,
            int maxVertical)
        {
            var reader = new JpegEntropyBitReader(scan.Data, readAhead: scan.RestartInterval == 0);
            var previousDc = new int[frame.Frame.Components.Length];
            var coefficients = new JpegBlock8x8();
            var samples = new JpegBlock8x8();
            var workspace = new double[JpegBlock8x8.CoefficientCount];
            var integerWorkspace = new int[JpegBlock8x8.CoefficientCount];
            if (scan.Header.Components.Length == 1)
            {
                DecodeNonInterleavedScan(reader, scan, frame, componentPlanes, previousDc, coefficients, samples, workspace, integerWorkspace);
                return;
            }

            var mcuWidth = maxHorizontal * 8;
            var mcuHeight = maxVertical * 8;
            var mcuColumns = DivideRoundUp(frame.Width, mcuWidth);
            var mcuRows = DivideRoundUp(frame.Height, mcuHeight);
            var mcuCount = mcuColumns * mcuRows;
            var components = new (int PlaneIndex, JpegHuffmanTable Dc, int[] DcDifferences, JpegHuffmanTable Ac, int[] AcCodes, JpegQuantizationTable Quantization)[scan.Header.Components.Length];
            for (var index = 0; index < components.Length; index++)
            {
                var component = scan.Header.Components[index];
                var planeIndex = frame.FindComponentIndex(component.Selector);
                var dc = scan.GetHuffmanTable(isAc: false, component.DcTableId);
                var ac = scan.GetHuffmanTable(isAc: true, component.AcTableId);
                components[index] = (planeIndex, dc, dc.GetLosslessDifferences(frame.Frame.SamplePrecision)!, ac,
                    ac.GetSequentialAc(), scan.GetQuantizationTable(componentPlanes[planeIndex].Component.QuantizationTableId));
            }

            var mcuIndex = 0;
            var restartIndex = 0;
            for (var mcuY = 0; mcuY < mcuRows; mcuY++)
            {
                for (var mcuX = 0; mcuX < mcuColumns; mcuX++)
                {
                    foreach (var scanComponent in components)
                    {
                        var planeIndex = scanComponent.PlaneIndex;
                        var plane = componentPlanes[planeIndex];
                        var component = plane.Component;

                        for (var vertical = 0; vertical < component.VerticalSamplingFactor; vertical++)
                        {
                            for (var horizontal = 0; horizontal < component.HorizontalSamplingFactor; horizontal++)
                            {
                                var componentBlockX = mcuX * component.HorizontalSamplingFactor + horizontal;
                                var componentBlockY = mcuY * component.VerticalSamplingFactor + vertical;
                                previousDc[planeIndex] = DecodeBlock(reader, scanComponent.Dc, scanComponent.DcDifferences, scanComponent.Ac, scanComponent.AcCodes, scanComponent.Quantization,
                                    previousDc[planeIndex], coefficients, samples, workspace, integerWorkspace, plane, componentBlockX * 8, componentBlockY * 8);
                            }
                        }
                    }

                    mcuIndex++;
                    if (scan.RestartInterval > 0
                        && mcuIndex < mcuCount
                        && mcuIndex % scan.RestartInterval == 0)
                    {
                        ConsumeRestartMarker(reader, previousDc, mcuIndex, ref restartIndex);
                    }
                }

            }
        }

        private static void DecodeNonInterleavedScan(
            JpegEntropyBitReader reader,
            ParsedSequentialScan scan,
            ParsedSequentialFrame frame,
            ComponentPlane[] componentPlanes,
            int[] previousDc,
            JpegBlock8x8 coefficients,
            JpegBlock8x8 samples,
            double[] workspace,
            int[] integerWorkspace)
        {
            var scanComponent = scan.Header.Components[0];
            var planeIndex = frame.FindComponentIndex(scanComponent.Selector);
            var plane = componentPlanes[planeIndex];
            var dcTable = scan.GetHuffmanTable(isAc: false, scanComponent.DcTableId);
            var dcDifferences = dcTable.GetLosslessDifferences(frame.Frame.SamplePrecision)!;
            var acTable = scan.GetHuffmanTable(isAc: true, scanComponent.AcTableId);
            var acCodes = acTable.GetSequentialAc();
            var quantizationTable = scan.GetQuantizationTable(plane.Component.QuantizationTableId);
            var dcZeroLength = dcTable.GetZeroCode(out var dcZero);
            var eobLength = acTable.GetZeroCode(out var eob);
            var repeatLength = dcZeroLength + eobLength;
            var repeatCode = (dcZero << eobLength) | eob;
            var pairCode = (repeatCode << repeatLength) | repeatCode;
            var detectRuns = plane.IsMonochrome && dcZeroLength != 0 && eobLength != 0 && repeatLength <= 16;
            var blockColumns = DivideRoundUp(plane.Width, 8);
            var blockRows = DivideRoundUp(plane.Height, 8);
            var mcuCount = blockColumns * blockRows;
            var mcuIndex = 0;
            var restartIndex = 0;
            for (var blockY = 0; blockY < blockRows; blockY++)
            {
                var destinationY = plane.IsMonochrome ? 0 : blockY * 8;
                for (var blockX = 0; blockX < blockColumns;)
                {
                    var run = 0;
                    if (detectRuns && reader.BufferedBitCount >= 2 * repeatLength &&
                        (int)(reader.BufferedBits >> (64 - 2 * repeatLength)) == pairCode)
                    {
                        var limit = blockColumns - blockX;
                        if (scan.RestartInterval != 0)
                        {
                            limit = Math.Min(limit, scan.RestartInterval - mcuIndex % scan.RestartInterval);
                        }

                        run = ReadRepeatedBlocks(reader, repeatLength, pairCode, limit);
                    }

                    if (run == 0)
                    {
                        previousDc[planeIndex] = DecodeBlock(reader, dcTable, dcDifferences, acTable, acCodes, quantizationTable,
                            previousDc[planeIndex], coefficients, samples, workspace, integerWorkspace, plane, blockX * 8, destinationY);
                        run = 1;
                    }
                    else
                    {
                        plane.WriteRepeatedMonochromeBlocks(blockX * 8, blockY * 8, run,
                            (long)previousDc[planeIndex] * quantizationTable.DcDivisor);
                    }

                    blockX += run;
                    mcuIndex += run;
                    if (scan.RestartInterval > 0
                        && mcuIndex < mcuCount
                        && mcuIndex % scan.RestartInterval == 0)
                    {
                        ConsumeRestartMarker(reader, previousDc, mcuIndex, ref restartIndex);
                    }
                }

                if (plane.IsMonochrome)
                {
                    plane.PackRows(blockY * 8);
                }
            }
        }

        private static int ReadRepeatedBlocks(JpegEntropyBitReader reader, int length, int pairCode, int limit)
        {
            if (limit < 2)
            {
                return 0;
            }

            var pairLength = 2 * length;
            reader.SkipBits(pairLength);
            var blocks = 2;
            while (blocks + 2 <= limit && reader.TryPeekBits(pairLength, out var pair) && pair == pairCode)
            {
                reader.SkipBits(pairLength);
                blocks += 2;
            }

            if (blocks < limit && reader.TryPeekBits(length, out var single) && single == (int)((uint)pairCode >> length))
            {
                reader.SkipBits(length);
                blocks++;
            }

            return blocks;
        }

        private static void ConsumeRestartMarker(
            JpegEntropyBitReader reader,
            int[] previousDc,
            int mcuIndex,
            ref int restartIndex)
        {
            byte marker;
            try
            {
                marker = reader.ReadRestartMarker();
            }
            catch (DicomCodecException exception)
            {
                throw CreateException($"JPEG restart marker at MCU {mcuIndex} could not be read: {exception.Message}");
            }

            var expectedMarker = (byte)(JpegMarker.RST0 + restartIndex);
            if (marker != expectedMarker)
            {
                throw CreateException(
                    $"JPEG restart marker sequence at MCU {mcuIndex} expected RST{restartIndex} but found RST{marker - JpegMarker.RST0}.");
            }

            Array.Clear(previousDc, 0, previousDc.Length);
            restartIndex = (restartIndex + 1) & 7;
        }

        private static int DecodeBlock(
            JpegEntropyBitReader bitReader,
            JpegHuffmanTable dcTable,
            int[] dcDifferences,
            JpegHuffmanTable acTable,
            int[] acCodes,
            JpegQuantizationTable quantizationTable,
            int previousDc,
            JpegBlock8x8 coefficients,
            JpegBlock8x8 samples,
            double[] workspace,
            int[] integerWorkspace,
            ComponentPlane plane,
            int blockX,
            int blockY)
        {
            var dc = previousDc + dcTable.DecodeSequentialDc(bitReader, dcDifferences, acCodes, out var entry);
            if (entry == 0)
            {
                plane.WriteConstantBlock(blockX, blockY, (long)dc * quantizationTable.DcDivisor);
                return dc;
            }

            var bits = bitReader.BufferedBits;
            var available = bitReader.BufferedBitCount;
            var next = 0;
            if (entry == JpegHuffmanTable.NoAcLookup)
            {
                entry = acTable.DecodeSequentialAc(bitReader, acCodes, 1, ref bits, ref available, out next);
                if (entry == 0)
                {
                    bitReader.SetBufferedBits(bits, available);
                    plane.WriteConstantBlock(blockX, blockY, (long)dc * quantizationTable.DcDivisor);
                    return dc;
                }
            }

            ref var block = ref MemoryMarshal.GetReference(integerWorkspace.AsSpan(0, 64));
            Unsafe.InitBlockUnaligned(ref Unsafe.As<int, byte>(ref block), 0, 64 * sizeof(int));
            var dequantizedDc = (long)dc * quantizationTable.DcDivisor;
            integerWorkspace[0] = unchecked((int)dequantizedDc);
            var magnitude = Math.Abs(dequantizedDc);
            var index = 1;
            var occupiedPositions = 0;
            var decodeCoefficients = quantizationTable.DecodeCoefficients;
            while (entry != 0)
            {
                var symbol = entry & 0xFF;
                if (symbol == 0xF0)
                {
                    index += 16;
                }
                else
                {
                    index += symbol >> 4;
                    if (index >= 64)
                    {
                        throw CreateException("JPEG sequential AC run exceeds block length.");
                    }

                    var coefficient = decodeCoefficients[index++];
                    var coefficientIndex = coefficient & 63;
                    var value = entry >> 8;
                    var dequantized = (coefficient >> 6) * value;
                    Unsafe.Add(ref block, coefficientIndex) = dequantized;
                    var sign = dequantized >> 31;
                    magnitude += (dequantized ^ sign) - sign;
                    occupiedPositions |= coefficientIndex;
                }

                if (index >= 64)
                {
                    break;
                }

                if (next != 0)
                {
                    entry = next >> 4;
                    next = 0;
                }
                else
                {
                    entry = acTable.DecodeSequentialAc(bitReader, acCodes, index, ref bits, ref available, out next);
                }
            }

            bitReader.SetBufferedBits(bits, available);
            if (JpegDct.CanUseIntegerInverse && magnitude <= JpegDct.MaximumIntegerInverseMagnitude(plane.SamplePrecision))
            {
                var horizontalFrequencies = FrequencyCount(occupiedPositions & 7);
                var verticalFrequencies = FrequencyCount(occupiedPositions >> 3);
                plane.WriteInverseBlock(blockX, blockY, integerWorkspace, horizontalFrequencies, verticalFrequencies);
            }
            else
            {
                coefficients[0] = dequantizedDc;
                for (var i = 1; i < integerWorkspace.Length; i++)
                {
                    coefficients[i] = integerWorkspace[i];
                }

                JpegDct.InverseSequentialInto(coefficients, samples, workspace, plane.SamplePrecision);
                plane.WriteBlock(blockX, blockY, samples);
            }

            return dc;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int FrequencyCount(int occupied) =>
            occupied == 0 ? 1 : occupied < 2 ? 2 : occupied < 4 ? 4 : 8;

        private static ParsedSequentialFrame ParseFrame(byte[] jpegFrame, int expectedSamplePrecision, out bool jfifColor)
        {
            var reader = new JpegMarkerReader(jpegFrame);
            var soi = reader.ReadNextSkippingMetadata();
            if (soi.Code != JpegMarker.SOI)
            {
                throw CreateException("JPEG sequential frame is missing SOI.");
            }

            JpegStartOfFrame? frame = null;
            var quantizationTables = new JpegQuantizationTable?[4];
            var dcHuffmanTables = new JpegHuffmanTable?[4];
            var acHuffmanTables = new JpegHuffmanTable?[4];
            var scans = new List<ParsedSequentialScan>();
            var restartInterval = 0;
            var reachedEndOfImage = false;
            var hasJfif = false;

            while (!reader.EndOfData && !reachedEndOfImage)
            {
                var segment = reader.ReadNext();
                if (JpegMarker.IsMetadata(segment.Code))
                {
                    var payload = segment.Payload;
                    hasJfif |= segment.Code == JpegMarker.APP0 && payload.Length >= 14 && payload[0] == 'J'
                        && payload[1] == 'F' && payload[2] == 'I' && payload[3] == 'F' && payload[4] == 0;
                    continue;
                }

                switch (segment.Code)
                {
                    case JpegMarker.DQT:
                        ParseQuantizationTables(segment.Payload, quantizationTables);
                        break;
                    case JpegMarker.SOF0:
                    case JpegMarker.SOF1:
                        frame = JpegStartOfFrame.Parse(segment);
                        break;
                    case JpegMarker.DHT:
                        ParseHuffmanTables(segment.Payload, dcHuffmanTables, acHuffmanTables);
                        break;
                    case JpegMarker.DRI:
                        restartInterval = JpegMarkerReader.ReadRestartInterval(segment.Payload);
                        break;
                    case JpegMarker.SOS:
                        var scan = JpegStartOfScan.Parse(segment);
                        scans.Add(new ParsedSequentialScan(
                            scan,
                            reader.ReadEntropySegment(),
                            quantizationTables,
                            dcHuffmanTables,
                            acHuffmanTables,
                            restartInterval));
                        break;
                    case JpegMarker.EOI:
                        reachedEndOfImage = true;
                        break;
                    default:
                        if (JpegMarker.IsRestart(segment.Code))
                        {
                            throw CreateException("JPEG sequential restart markers are not supported.");
                        }

                        throw CreateException($"JPEG sequential marker 0x{segment.Code:X2} is not supported.");
                }

            }

            if (frame == null)
            {
                throw CreateException("JPEG sequential frame is missing SOF.");
            }

            if (frame.SamplePrecision != expectedSamplePrecision)
            {
                throw CreateException("JPEG sequential frame sample precision does not match expected pixel data.");
            }

            ValidateComponentCount(frame.Components.Length);
            jfifColor = hasJfif && frame.Components.Length == 3;

            if (scans.Count == 0)
            {
                throw CreateException("JPEG sequential frame is missing SOS.");
            }

            if (!reachedEndOfImage)
            {
                throw CreateException("JPEG sequential frame is missing EOI.");
            }

            var parsed = new ParsedSequentialFrame(frame, scans.ToArray());
            parsed.ValidateScans();
            return parsed;
        }

        private static bool TryReadConstantMonochromeBlock(byte[] samples, int width, int blockX, int blockY, out int dc)
        {
            ref var first = ref samples[blockY * width + blockX];
            var row = first * 0x0101010101010101UL;
            for (var y = 0; y < 8; y++)
            {
                if (Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref first, y * width)) != row)
                {
                    dc = 0;
                    return false;
                }
            }

            dc = (first - 128) * 64;
            return true;
        }

        private static void ReadTransposedColorBlock(byte[] samples, int width, int component, int blockX, int blockY,
            bool subsample, int[] block)
        {
            var stride = width * 3;
            var offset = blockY * stride + blockX * 3 + component;
            ref var input = ref MemoryMarshal.GetReference(samples.AsSpan(offset, 7 * stride + (subsample ? 46 : 22)));
            ref var output = ref MemoryMarshal.GetReference(block.AsSpan(0, 64));
            for (var y = 0; y < 8; y++)
            {
                ref var row = ref Unsafe.Add(ref input, y * stride);
                ref var column = ref Unsafe.Add(ref output, y);
                if (subsample)
                {
                    column = AverageChroma(ref row, 0);
                    Unsafe.Add(ref column, 8) = AverageChroma(ref row, 6);
                    Unsafe.Add(ref column, 16) = AverageChroma(ref row, 12);
                    Unsafe.Add(ref column, 24) = AverageChroma(ref row, 18);
                    Unsafe.Add(ref column, 32) = AverageChroma(ref row, 24);
                    Unsafe.Add(ref column, 40) = AverageChroma(ref row, 30);
                    Unsafe.Add(ref column, 48) = AverageChroma(ref row, 36);
                    Unsafe.Add(ref column, 56) = AverageChroma(ref row, 42);
                }
                else
                {
                    column = row - 128;
                    Unsafe.Add(ref column, 8) = Unsafe.Add(ref row, 3) - 128;
                    Unsafe.Add(ref column, 16) = Unsafe.Add(ref row, 6) - 128;
                    Unsafe.Add(ref column, 24) = Unsafe.Add(ref row, 9) - 128;
                    Unsafe.Add(ref column, 32) = Unsafe.Add(ref row, 12) - 128;
                    Unsafe.Add(ref column, 40) = Unsafe.Add(ref row, 15) - 128;
                    Unsafe.Add(ref column, 48) = Unsafe.Add(ref row, 18) - 128;
                    Unsafe.Add(ref column, 56) = Unsafe.Add(ref row, 21) - 128;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int AverageChroma(ref byte row, int offset) =>
            ((Unsafe.Add(ref row, offset) + Unsafe.Add(ref row, offset + 3) + ((offset / 6) & 1)) >> 1) - 128;

        private static void ReadSampleBlock<T>(T[] samples, int width, int height, int componentCount, int component, int blockX, int blockY,
            int samplePrecision, int[] block) where T : struct
        {
            var levelShift = 1 << (samplePrecision - 1);
            if (blockX + 8 <= width && blockY + 8 <= height)
            {
                var stride = width * componentCount;
                var row = blockY * stride + blockX * componentCount + component;
                if (typeof(T) == typeof(byte) && componentCount == 3)
                {
                    ref var input = ref MemoryMarshal.GetReference(samples.AsSpan(row, 7 * stride + 22));
                    for (var target = 0; target < 64; target += 8)
                    {
                        var source = target / 8 * stride;
                        block[target] = ReadSample(ref Unsafe.Add(ref input, source)) - levelShift;
                        block[target + 1] = ReadSample(ref Unsafe.Add(ref input, source + 3)) - levelShift;
                        block[target + 2] = ReadSample(ref Unsafe.Add(ref input, source + 6)) - levelShift;
                        block[target + 3] = ReadSample(ref Unsafe.Add(ref input, source + 9)) - levelShift;
                        block[target + 4] = ReadSample(ref Unsafe.Add(ref input, source + 12)) - levelShift;
                        block[target + 5] = ReadSample(ref Unsafe.Add(ref input, source + 15)) - levelShift;
                        block[target + 6] = ReadSample(ref Unsafe.Add(ref input, source + 18)) - levelShift;
                        block[target + 7] = ReadSample(ref Unsafe.Add(ref input, source + 21)) - levelShift;
                    }

                    return;
                }

                if (componentCount == 1 && Vector.IsHardwareAccelerated && Vector<int>.Count == 8)
                {
                    var shift = new Vector<int>(levelShift);
                    for (var target = 0; target < 64; target += 8, row += stride)
                    {
                        Vector<int> pixels;
                        if (typeof(T) == typeof(byte))
                        {
                            // Every row has eight contiguous samples here. Widen its first eight byte lanes to int.
                            var packed = Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<T, byte>(ref samples[row]));
                            Vector.Widen(Vector.AsVectorByte(new Vector<ulong>(packed)), out var words, out _);
                            Vector.Widen(words, out var values, out _);
                            pixels = Vector.AsVectorInt32(values);
                        }
                        else
                        {
                            pixels = new Vector<int>((int[])(object)samples, row);
                        }

                        (pixels - shift).CopyTo(block, target);
                    }

                    return;
                }

                for (var target = 0; target < 64; target += 8, row += stride)
                {
                    var source = row;
                    for (var x = 0; x < 8; x++, source += componentCount)
                    {
                        block[target + x] = ReadSample(ref samples[source]) - levelShift;
                    }
                }

                return;
            }

            for (var y = 0; y < 8; y++)
            {
                var sourceRow = Math.Min(blockY + y, height - 1) * width * componentCount + component;
                var targetRow = y * 8;
                for (var x = 0; x < 8; x++)
                {
                    var sourceX = Math.Min(blockX + x, width - 1);
                    block[targetRow + x] = ReadSample(ref samples[sourceRow + sourceX * componentCount]) - levelShift;
                }
            }

        }

        private static void ReadSubsampledChromaBlock<T>(T[] samples, int width, int height, int componentCount, int component,
            int blockX, int blockY, int samplePrecision, int[] block) where T : struct
        {
            var levelShift = 1 << (samplePrecision - 1);
            if (blockX * 2 + 16 <= width && blockY + 8 <= height)
            {
                var stride = width * componentCount;
                var row = blockY * stride + blockX * 2 * componentCount + component;
                ref var input = ref MemoryMarshal.GetReference(samples.AsSpan(row, 7 * stride + 15 * componentCount + 1));
                for (var target = 0; target < 64; target += 8)
                {
                    var source = target / 8 * stride;
                    for (var x = 0; x < 8; x++, source += 2 * componentCount)
                    {
                        var first = ReadSample(ref Unsafe.Add(ref input, source));
                        var second = ReadSample(ref Unsafe.Add(ref input, source + componentCount));
                        block[target + x] = ((first + second + (x & 1)) >> 1) - levelShift;
                    }
                }

                return;
            }

            for (var y = 0; y < 8; y++)
            {
                var sourceRow = Math.Min(blockY + y, height - 1) * width * componentCount + component;
                var targetRow = y * 8;
                for (var x = 0; x < 8; x++)
                {
                    var sourceX = Math.Min((blockX + x) * 2, width - 1);
                    var nextSourceX = Math.Min(sourceX + 1, width - 1);
                    var first = ReadSample(ref samples[sourceRow + sourceX * componentCount]);
                    var second = ReadSample(ref samples[sourceRow + nextSourceX * componentCount]);
                    block[targetRow + x] = ((first + second + (x & 1)) / 2) - levelShift;
                }
            }

        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ReadSample<T>(ref T sample) where T : struct =>
            typeof(T) == typeof(byte) ? Unsafe.As<T, byte>(ref sample) : Unsafe.As<T, int>(ref sample);

        private static void WriteSampleBlock(int[] output, int width, int height, int componentCount, int component, int blockX, int blockY, JpegBlock8x8 block, int samplePrecision)
        {
            for (var y = 0; y < 8 && blockY + y < height; y++)
            {
                for (var x = 0; x < 8 && blockX + x < width; x++)
                {
                    output[((blockY + y) * width + blockX + x) * componentCount + component] = ClampToSamplePrecision(ToInt(block[y, x] + (1 << (samplePrecision - 1))), samplePrecision);
                }
            }
        }

        private static byte ClampToByte(int value)
        {
            if (value < 0)
            {
                return 0;
            }

            if (value > 255)
            {
                return 255;
            }

            return (byte)value;
        }

        private static int ClampToSamplePrecision(int value, int samplePrecision)
        {
            var maximum = (1 << samplePrecision) - 1;
            return Math.Max(0, Math.Min(maximum, value));
        }

        private static JpegQuantizationTable[] CreateQuantizationTables(int componentCount, int quality)
        {
            var luminance = CreateQuantizationTable(LuminanceQuantization, quality);
            return componentCount == 3
                ? new[] { luminance, CreateQuantizationTable(ChrominanceQuantization, quality) }
                : new[] { luminance };
        }

        private static JpegQuantizationTable CreateQuantizationTable(int[] source, int quality)
        {
            if (quality < 1 || quality > 100)
            {
                throw CreateException("JPEG quality must be in the range 1..100.");
            }

            var scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
            var divisors = new int[64];
            for (var index = 0; index < divisors.Length; index++)
            {
                var value = (source[index] * scale + 50) / 100;
                divisors[index] = Math.Max(1, Math.Min(255, value));
            }

            return new JpegQuantizationTable(divisors);
        }

        private static byte[] CreateQuantizationPayload(int tableId, JpegQuantizationTable table)
        {
            if (tableId < 0 || tableId > 15)
            {
                throw new ArgumentOutOfRangeException(nameof(tableId));
            }

            var payload = new byte[65];
            payload[0] = (byte)tableId;
            var zigzag = JpegZigZag.ToZigZag(table.ToBlock());
            for (var index = 0; index < zigzag.Length; index++)
            {
                payload[index + 1] = (byte)ToInt(zigzag[index]);
            }

            return payload;
        }

        private static void ParseQuantizationTables(byte[] payload, JpegQuantizationTable?[] tables)
        {
            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            var offset = 0;
            while (offset < payload.Length)
            {
                var info = payload[offset++];
                var precision = info >> 4;
                var id = info & 0x0F;
                if (id >= tables.Length)
                {
                    throw CreateException($"JPEG quantization table id {id} is not supported.");
                }

                var entrySize = precision == 0 ? 1 : 2;
                if (precision > 1)
                {
                    throw CreateException($"JPEG quantization table precision {precision} is not supported.");
                }

                if (offset + 64 * entrySize > payload.Length)
                {
                    throw CreateException("JPEG quantization table payload is truncated.");
                }

                var zigzag = new double[64];
                for (var index = 0; index < zigzag.Length; index++)
                {
                    var divisor = precision == 0
                        ? payload[offset++]
                        : (payload[offset++] << 8) | payload[offset++];
                    if (divisor == 0)
                    {
                        throw CreateException("JPEG quantization table contains a zero divisor.");
                    }

                    zigzag[index] = divisor;
                }

                var block = JpegZigZag.FromZigZag(zigzag);
                var divisors = new int[64];
                for (var index = 0; index < divisors.Length; index++)
                {
                    divisors[index] = ToInt(block[index]);
                }

                tables[id] = new JpegQuantizationTable(divisors, forDecoding: true);
            }
        }

        private static void ParseHuffmanTables(byte[] payload, JpegHuffmanTable?[] dcTables, JpegHuffmanTable?[] acTables)
        {
            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            var offset = 0;
            while (offset < payload.Length)
            {
                var info = payload[offset++];
                var tableClass = info >> 4;
                var id = info & 0x0F;
                if (id >= dcTables.Length)
                {
                    throw CreateException($"JPEG Huffman table id {id} is not supported.");
                }

                if (offset + 16 > payload.Length)
                {
                    throw CreateException("JPEG Huffman table payload is too short.");
                }

                var counts = payload.AsSpan(offset, 16);
                offset += 16;

                var valueCount = 0;
                foreach (var count in counts)
                {
                    valueCount += count;
                }

                if (offset + valueCount > payload.Length)
                {
                    throw CreateException("JPEG Huffman table values exceed payload length.");
                }

                var values = payload.AsSpan(offset, valueCount);
                offset += valueCount;

                if (tableClass > 1)
                {
                    throw CreateException($"JPEG Huffman table class {tableClass} is not supported.");
                }
                var luminance = tableClass == 0 ? JpegStandardHuffmanTables.DcLuminance : JpegStandardHuffmanTables.AcLuminance;
                var chrominance = tableClass == 0 ? JpegStandardHuffmanTables.DcChrominance : JpegStandardHuffmanTables.AcChrominance;
                var tables = tableClass == 0 ? dcTables : acTables;
                var slot = tableClass * 4 + id;
                var table = Volatile.Read(ref RecentDecodeTables[slot]);
                if (table == null || !table.MatchesDefinition(counts, values))
                {
                    table = luminance.MatchesDefinition(counts, values) ? luminance
                        : chrominance.MatchesDefinition(counts, values) ? chrominance
                        : JpegHuffmanTable.Build(counts.ToArray(), values.ToArray(), forDecoding: true);
                    Volatile.Write(ref RecentDecodeTables[slot], table);
                }
                tables[id] = table;
            }
        }

        private static byte[] CreateStartOfFramePayload(int width, int height, int componentCount, int samplePrecision, bool useYbrFull422)
        {
            var payload = new byte[6 + componentCount * 3];
            payload[0] = (byte)samplePrecision;
            payload[1] = (byte)(height >> 8);
            payload[2] = (byte)height;
            payload[3] = (byte)(width >> 8);
            payload[4] = (byte)width;
            payload[5] = (byte)componentCount;
            for (var component = 0; component < componentCount; component++)
            {
                var offset = 6 + component * 3;
                payload[offset] = (byte)(component + 1);
                payload[offset + 1] = useYbrFull422 && component == 0 ? (byte)0x21 : (byte)0x11;
                payload[offset + 2] = (byte)GetComponentTableId(component, componentCount);
            }

            return payload;
        }

        private static byte[] CreateStartOfScanPayload(int componentCount)
        {
            var payload = new byte[1 + componentCount * 2 + 3];
            payload[0] = (byte)componentCount;
            for (var component = 0; component < componentCount; component++)
            {
                var offset = 1 + component * 2;
                payload[offset] = (byte)(component + 1);
                var table = GetComponentTableId(component, componentCount);
                payload[offset + 1] = (byte)((table << 4) | table);
            }

            var tail = 1 + componentCount * 2;
            payload[tail] = 0;
            payload[tail + 1] = 63;
            payload[tail + 2] = 0;
            return payload;
        }

        private static byte[] CreateJfifPayload()
        {
            return new byte[]
            {
                (byte)'J',
                (byte)'F',
                (byte)'I',
                (byte)'F',
                0,
                1,
                1,
                0,
                0,
                1,
                0,
                1,
                0,
                0
            };
        }

        private static int GetComponentTableId(int component, int componentCount)
        {
            return componentCount == 3 && component > 0 ? 1 : 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int PackMagnitude(int value)
        {
            var index = value + CachedMagnitude;
            return (uint)index < (uint)PackedMagnitudes.Length ? PackedMagnitudes[index] : PackUncachedMagnitude(value);
        }

        private static int[] CreatePackedMagnitudes()
        {
            var values = new int[2 * CachedMagnitude + 1];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = PackUncachedMagnitude(index - CachedMagnitude);
            }

            return values;
        }

        private static int PackUncachedMagnitude(int value)
        {
            var magnitude = Math.Abs(value);
            var category = 0;
            while (magnitude >= MagnitudeCategories.Length)
            {
                category += 8;
                magnitude >>= 8;
            }

            category += MagnitudeCategories[magnitude];
            var amplitude = value < 0 ? value + ((1 << category) - 1) : value;
            // Sequential input is at most 16 bits. Its quantized amplitude fits in the upper 19 bits.
            return (amplitude << 13) | (category << 8) | category;
        }

        private static byte[] CreateMagnitudeCategories()
        {
            var categories = new byte[256];
            for (var value = 1; value < categories.Length; value++)
            {
                categories[value] = (byte)(categories[value >> 1] + 1);
            }

            return categories;
        }

        private static int ToInt(double value)
        {
            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        }

        private static int DivideRoundUp(int value, int divisor)
        {
            return (value + divisor - 1) / divisor;
        }

        private static void ValidateDimensions(int width, int height)
        {
            if (width <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width));
            }

            if (height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(height));
            }
        }

        private static void ValidateComponentCount(int componentCount)
        {
            if (componentCount != 1 && componentCount != 3)
            {
                throw CreateException($"JPEG sequential component count {componentCount} is not supported.");
            }
        }

        private void ValidateSamplePrecision(int samplePrecision)
        {
            if (samplePrecision == 8)
            {
                return;
            }

            if (_process == JpegSequentialProcess.Extended && samplePrecision == 12)
            {
                return;
            }

            throw CreateException("JPEG sequential codec supports 8-bit samples and 12-bit samples only for Process 2/4.");
        }

        private static int[] ApplySmoothing(
            int[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int smoothingFactor)
        {
            var smoothed = new int[samples.Length];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    for (var component = 0; component < componentCount; component++)
                    {
                        long neighborSum = 0;
                        var neighborCount = 0;
                        for (var offsetY = -1; offsetY <= 1; offsetY++)
                        {
                            var neighborY = y + offsetY;
                            if (neighborY < 0 || neighborY >= height)
                            {
                                continue;
                            }

                            for (var offsetX = -1; offsetX <= 1; offsetX++)
                            {
                                if (offsetX == 0 && offsetY == 0)
                                {
                                    continue;
                                }

                                var neighborX = x + offsetX;
                                if (neighborX < 0 || neighborX >= width)
                                {
                                    continue;
                                }

                                neighborSum += samples[(neighborY * width + neighborX) * componentCount + component];
                                neighborCount++;
                            }
                        }

                        var index = (y * width + x) * componentCount + component;
                        var center = samples[index];
                        var neighborAverage = neighborCount == 0
                            ? center
                            : (int)((neighborSum + neighborCount / 2) / neighborCount);
                        var weighted = (long)center * (100L - smoothingFactor)
                            + (long)neighborAverage * smoothingFactor;
                        var rounded = weighted >= 0
                            ? (weighted + 50) / 100
                            : (weighted - 50) / 100;
                        smoothed[index] = ClampToSamplePrecision((int)Math.Max(int.MinValue, Math.Min(int.MaxValue, rounded)), samplePrecision);
                    }
                }
            }

            return smoothed;
        }

        private static DicomCodecException CreateException(string message)
        {
            return new DicomCodecException(message);
        }

        private sealed class ParsedSequentialFrame
        {
            public ParsedSequentialFrame(
                JpegStartOfFrame frame,
                ParsedSequentialScan[] scans)
            {
                Frame = frame;
                Scans = scans;
            }

            public int Width => Frame.Width;

            public int Height => Frame.Height;

            public int ComponentCount => Frame.Components.Length;

            public JpegStartOfFrame Frame { get; }

            public ParsedSequentialScan[] Scans { get; }

            public int FindComponentIndex(int selector)
            {
                for (var index = 0; index < Frame.Components.Length; index++)
                {
                    if (Frame.Components[index].Identifier == selector)
                    {
                        return index;
                    }
                }

                throw CreateException($"JPEG scan references unknown component {selector}.");
            }

            public void ValidateScans()
            {
                var decodedComponents = new bool[Frame.Components.Length];
                foreach (var scan in Scans)
                {
                    if (scan.Header.SpectralSelectionStart != 0
                        || scan.Header.SpectralSelectionEnd != 63
                        || scan.Header.SuccessiveApproximationHigh != 0
                        || scan.Header.SuccessiveApproximationLow != 0)
                    {
                        throw CreateException("JPEG sequential scan parameters require Ss=0, Se=63, Ah=0, and Al=0.");
                    }

                    foreach (var component in scan.Header.Components)
                    {
                        var componentIndex = FindComponentIndex(component.Selector);
                        if (decodedComponents[componentIndex])
                        {
                            throw CreateException($"JPEG sequential frame contains duplicate scan coverage for component {component.Selector}.");
                        }

                        scan.GetQuantizationTable(Frame.Components[componentIndex].QuantizationTableId);
                        scan.GetHuffmanTable(isAc: false, component.DcTableId);
                        scan.GetHuffmanTable(isAc: true, component.AcTableId);
                        decodedComponents[componentIndex] = true;
                    }
                }

                for (var componentIndex = 0; componentIndex < decodedComponents.Length; componentIndex++)
                {
                    if (!decodedComponents[componentIndex])
                    {
                        throw CreateException($"JPEG sequential frame is missing scan data for component {Frame.Components[componentIndex].Identifier}.");
                    }
                }
            }
        }

        private sealed class ParsedSequentialScan
        {
            private readonly JpegQuantizationTable?[] _quantizationTables;
            private readonly JpegHuffmanTable?[] _dcHuffmanTables;
            private readonly JpegHuffmanTable?[] _acHuffmanTables;

            public ParsedSequentialScan(
                JpegStartOfScan header,
                ArraySegment<byte> data,
                JpegQuantizationTable?[] quantizationTables,
                JpegHuffmanTable?[] dcHuffmanTables,
                JpegHuffmanTable?[] acHuffmanTables,
                int restartInterval)
            {
                Header = header;
                Data = data;
                _quantizationTables = (JpegQuantizationTable?[])quantizationTables.Clone();
                _dcHuffmanTables = (JpegHuffmanTable?[])dcHuffmanTables.Clone();
                _acHuffmanTables = (JpegHuffmanTable?[])acHuffmanTables.Clone();
                RestartInterval = restartInterval;
            }

            public JpegStartOfScan Header { get; }

            public ArraySegment<byte> Data { get; }

            public int RestartInterval { get; }

            public JpegQuantizationTable GetQuantizationTable(int id)
            {
                var table = id >= 0 && id < _quantizationTables.Length ? _quantizationTables[id] : null;
                return table ?? throw CreateException($"JPEG sequential scan is missing quantization table {id}.");
            }

            public JpegHuffmanTable GetHuffmanTable(bool isAc, int id)
            {
                var tables = isAc ? _acHuffmanTables : _dcHuffmanTables;
                var table = id >= 0 && id < tables.Length ? tables[id] : null;
                return table ?? throw CreateException($"JPEG sequential scan is missing {(isAc ? "AC" : "DC")} Huffman table {id}.");
            }
        }

        private sealed class ComponentPlane
        {
            private readonly int[] _samples;
            private readonly int _levelShift;
            private readonly int _maximumSample;

            public ComponentPlane(JpegFrameComponent component, int width, int height, int samplePrecision, bool monochrome, bool littleEndianWords)
            {
                Component = component;
                Width = width;
                Height = height;
                SamplePrecision = samplePrecision;
                IsMonochrome = monochrome;
                var pixels = checked(width * height);
                if (monochrome)
                {
                    if (littleEndianWords)
                    {
                        ByteOutput = new byte[checked(2 * pixels)];
                    }
                    else if (samplePrecision == 8)
                    {
                        ByteOutput = new byte[pixels];
                    }
                    else
                    {
                        WideOutput = new ushort[pixels];
                    }
                }

                _samples = ArrayPool<int>.Shared.Rent(monochrome ? width * Math.Min(height, 8) : pixels);
                _levelShift = 1 << (samplePrecision - 1);
                _maximumSample = (1 << samplePrecision) - 1;
            }

            public JpegFrameComponent Component { get; }

            public int Width { get; }

            public int Height { get; }
            public int SamplePrecision { get; }
            public int[] Samples => _samples;
            public bool IsMonochrome { get; }
            public byte[]? ByteOutput { get; }
            public ushort[]? WideOutput { get; }

            public void PackRows(int firstRow)
            {
                var offset = firstRow * Width;
                var count = Math.Min(8, Height - firstRow) * Width;
                if (SamplePrecision == 12 && ByteOutput != null)
                {
                    JpegSamplePacking.PackLittleEndianWords(_samples, count, ByteOutput, offset);
                }
                else if (ByteOutput != null)
                {
                    JpegSamplePacking.PackEightBit(_samples, count, ByteOutput, offset);
                }
                else
                {
                    JpegSamplePacking.PackWide(_samples, count, WideOutput!, offset);
                }
            }

            public int GetSample(int x, int y)
            {
                return _samples[y * Width + x];
            }

            public bool HasFullSampling(int maxHorizontal, int maxVertical) =>
                Component.HorizontalSamplingFactor == maxHorizontal && Component.VerticalSamplingFactor == maxVertical;

            public bool HasFilteredHorizontalSampling(int maxHorizontal, int maxVertical) =>
                Component.HorizontalSamplingFactor * 2 == maxHorizontal && Component.VerticalSamplingFactor == maxVertical && Width > 2;

            public int GetUpsampledSample(int x, int y, int maxHorizontal, int maxVertical)
            {
                if (HasFullSampling(maxHorizontal, maxVertical))
                {
                    return GetSample(x, y);
                }

                var sampleY = Component.VerticalSamplingFactor == maxVertical ? y : y * Component.VerticalSamplingFactor / maxVertical;
                if (HasFilteredHorizontalSampling(maxHorizontal, maxVertical))
                {
                    var sampleX = x / 2;
                    if (x == 0 || x == Width * 2 - 1)
                    {
                        return GetSample(sampleX, sampleY);
                    }

                    if ((x & 1) == 0)
                    {
                        return (GetSample(sampleX, sampleY) * 3 + GetSample(sampleX - 1, sampleY) + 1) >> 2;
                    }

                    return (GetSample(sampleX, sampleY) * 3 + GetSample(sampleX + 1, sampleY) + 2) >> 2;
                }

                var nearestSampleX = x * Component.HorizontalSamplingFactor / maxHorizontal;
                return GetSample(nearestSampleX, sampleY);
            }

            public void WriteBlock(int blockX, int blockY, JpegBlock8x8 block)
            {
                var columns = Math.Min(8, Width - blockX);
                var rows = Math.Min(8, Height - blockY);
                for (var y = 0; y < rows; y++)
                {
                    var offset = (blockY + y) * Width + blockX;
                    for (var x = 0; x < columns; x++)
                    {
                        _samples[offset + x] = ToSample(block[y * 8 + x]);
                    }
                }
            }

            public void WriteRepeatedMonochromeBlocks(int x, int firstRow, int blocks, long coefficient)
            {
                var shifted = ((coefficient + 4) >> 3) + _levelShift;
                var sample = (int)Math.Max(0, Math.Min(_maximumSample, shifted));
                var columns = Math.Min(blocks * 8, Width - x);
                var rows = Math.Min(8, Height - firstRow);
                if (columns == Width)
                {
                    _samples.AsSpan(0, rows * Width).Fill(sample);
                    return;
                }

                for (var row = 0; row < rows; row++)
                {
                    _samples.AsSpan(row * Width + x, columns).Fill(sample);
                }
            }

            public void WriteConstantBlock(int blockX, int blockY, long coefficient)
            {
                var shifted = ((coefficient + 4) >> 3) + _levelShift;
                var sample = (int)Math.Max(0, Math.Min(_maximumSample, shifted));
                var columns = Math.Min(8, Width - blockX);
                var rows = Math.Min(8, Height - blockY);
                if (columns <= 0)
                {
                    return;
                }

                if (columns == 8 && rows == 8 && Vector.IsHardwareAccelerated && Vector<int>.Count == 8)
                {
                    var value = new Vector<int>(sample);
                    var stride = Width;
                    ref var start = ref MemoryMarshal.GetReference(_samples.AsSpan(blockY * stride + blockX, 7 * stride + 8));
                    for (var row = 0; row < 8; row++)
                    {
                        Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref start, row * stride)), value);
                    }

                    return;
                }

                for (var y = 0; y < rows; y++)
                {
                    var offset = (blockY + y) * Width + blockX;
                    _samples.AsSpan(offset, columns).Fill(sample);
                }
            }

            public void WriteInverseBlock(int blockX, int blockY, int[] block, int horizontalFrequencies, int verticalFrequencies)
            {
                var columns = Math.Min(8, Width - blockX);
                var rows = Math.Min(8, Height - blockY);
                if (columns <= 0 || rows <= 0)
                {
                    return;
                }

                var offset = blockY * Width + blockX;
                if (columns == 8 && rows == 8)
                {
                    JpegDct.InverseSequentialIntegerInto(block, SamplePrecision, horizontalFrequencies, verticalFrequencies,
                        _samples, offset, Width);
                    return;
                }

                JpegDct.InverseSequentialIntegerInto(block, SamplePrecision, horizontalFrequencies, verticalFrequencies);
                for (var y = 0; y < rows; y++)
                {
                    Array.Copy(block, y * 8, _samples, offset + y * Width, columns);
                }
            }

            private int ToSample(double value)
            {
                var shifted = value + _levelShift;
                return shifted <= 0 ? 0 : shifted >= _maximumSample ? _maximumSample : (int)(shifted + 0.5);
            }
        }
    }
}

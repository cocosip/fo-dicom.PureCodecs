using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegLosslessScanCodec
    {
        private static readonly byte[] CategoryByMagnitude = CreateCategoryByMagnitude();
        private readonly JpegHuffmanTable _table;

        private JpegLosslessScanCodec(JpegHuffmanTable table)
        {
            _table = table;
        }

        public static JpegLosslessScanCodec CreateDefault()
        {
            return new JpegLosslessScanCodec(CreateDefaultHuffmanTable());
        }

        internal static JpegHuffmanTable CreateDefaultHuffmanTableForFrame()
        {
            return CreateDefaultHuffmanTable();
        }

        internal static byte[] EncodeWithOptimalTable(
            int[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int selectionValue,
            out JpegHuffmanTable table)
        {
            var sampleCount = width * height * componentCount;
            ValidateShape(samples, width, height, samplePrecision, sampleCount);
            ValidateComponentCount(componentCount);

            var amplitudes = ArrayPool<int>.Shared.Rent(sampleCount);
            try
            {
                var frequencies = new int[256];
                CollectAmplitudes(samples, width, height, componentCount, samplePrecision, selectionValue,
                    amplitudes, frequencies);

                table = JpegHuffmanTable.CreateOptimal(frequencies);
                var writer = new JpegEntropyBitWriter();
                for (var index = 0; index < sampleCount; index++)
                {
                    var amplitude = amplitudes[index];
                    var category = amplitude & 31;
                    table.Encode(writer, category);
                    if (category > 0 && category != 16)
                    {
                        writer.WriteBits(amplitude >> 5, category);
                    }
                }

                return writer.ToArray();
            }
            finally
            {
                ArrayPool<int>.Shared.Return(amplitudes);
            }
        }

        private static void CollectAmplitudes(int[] samples, int width, int height, int componentCount,
            int samplePrecision, int selectionValue, int[] amplitudes, int[] frequencies)
        {
            var midpoint = 1 << (samplePrecision - 1);
            var maximum = (midpoint << 1) - 1;
            var wrapDifference = samplePrecision == 16;
            if ((selectionValue == 1 || selectionValue == 2) && (componentCount == 1 || componentCount == 3))
            {
                // Predictor state is per component, so the ordered loop can carry it in
                // registers instead of re-deriving it from the row and column position.
                var stride = width * componentCount;
                var previous = new int[componentCount];
                var above = selectionValue == 2;
                for (var row = 0; row < height; row++)
                {
                    var start = row * stride;
                    var end = start + stride;
                    if (row == 0 || !above)
                    {
                        for (var component = 0; component < componentCount; component++)
                        {
                            previous[component] = row == 0 ? midpoint : samples[start - stride + component];
                        }

                        for (var component = 0; component < componentCount; component++)
                        {
                            var sample = samples[start + component];
                            ValidateEncodeSample(sample, samplePrecision, maximum);
                            var difference = Difference(sample, previous[component], wrapDifference);
                            previous[component] = sample;
                            Emit(difference, start + component, amplitudes, frequencies);
                        }

                        for (var index = start + componentCount; index < end;)
                        {
                            for (var component = 0; component < componentCount; component++, index++)
                            {
                                var sample = samples[index];
                                ValidateEncodeSample(sample, samplePrecision, maximum);
                                var difference = Difference(sample, previous[component], wrapDifference);
                                previous[component] = sample;
                                Emit(difference, index, amplitudes, frequencies);
                            }
                        }

                        continue;
                    }

                    for (var index = start; index < end; index++)
                    {
                        var sample = samples[index];
                        ValidateEncodeSample(sample, samplePrecision, maximum);
                        Emit(Difference(sample, samples[index - stride], wrapDifference), index, amplitudes, frequencies);
                    }
                }

                return;
            }

            var genericStride = width * componentCount;
            var offset = 0;
            for (var row = 0; row < height; row++)
            {
                for (var column = 0; column < genericStride; column++, offset++)
                {
                    var sample = samples[offset];
                    if ((uint)sample > (uint)maximum)
                    {
                        ValidateSample(sample, samplePrecision);
                    }

                    var prediction = PredictWithoutRestarts(samples, offset, genericStride, componentCount, row == 0,
                        column < componentCount, midpoint, selectionValue);
                    Emit(Difference(sample, prediction, wrapDifference), offset, amplitudes, frequencies);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Difference(int sample, int prediction, bool wrapDifference)
        {
            var difference = sample - prediction;
            return wrapDifference ? unchecked((short)difference) : difference;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Emit(int difference, int index, int[] amplitudes, int[] frequencies)
        {
            var magnitude = difference < 0 ? -difference : difference;
            var category = magnitude < 256 ? CategoryByMagnitude[magnitude] : CategoryByMagnitude[magnitude >> 8] + 8;
            frequencies[category]++;
            amplitudes[index] = (EncodeMagnitude(difference, category) << 5) | category;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ValidateEncodeSample(int sample, int samplePrecision, int maximum)
        {
            if ((uint)sample > (uint)maximum)
            {
                ValidateSample(sample, samplePrecision);
            }
        }

        private static byte[] CreateCategoryByMagnitude()
        {
            var categories = new byte[256];
            for (var magnitude = 1; magnitude < categories.Length; magnitude++)
            {
                var bits = 0;
                for (var value = magnitude; value > 0; value >>= 1)
                {
                    bits++;
                }

                categories[magnitude] = (byte)bits;
            }

            return categories;
        }

        public static JpegLosslessScanCodec Create(JpegHuffmanTable table)
        {
            return new JpegLosslessScanCodec(table ?? throw new ArgumentNullException(nameof(table)));
        }

        public byte[] Encode(int[] samples, int width, int height, int samplePrecision, int selectionValue)
        {
            return EncodeInterleaved(samples, width, height, componentCount: 1, samplePrecision, selectionValue);
        }

        public byte[] EncodeInterleaved(
            int[] samples,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int selectionValue)
        {
            ValidateShape(samples, width, height, samplePrecision, width * height * componentCount);
            ValidateComponentCount(componentCount);

            var writer = new JpegEntropyBitWriter();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    for (var component = 0; component < componentCount; component++)
                    {
                        var index = GetInterleavedIndex(width, componentCount, x, y, component);
                        var sample = samples[index];
                        ValidateSample(sample, samplePrecision);

                        var prediction = PredictInterleaved(samples, width, componentCount, x, y, component, samplePrecision, selectionValue);
                        var difference = NormalizeDifferenceForEntropy(sample - prediction, samplePrecision);
                        var category = GetCategory(difference);
                        _table.Encode(writer, category);
                        // JPEG Lossless category 16 represents the sole magnitude
                        // value 32768 and has no following amplitude bits.
                        if (category > 0 && category != 16)
                        {
                            writer.WriteBits(EncodeMagnitude(difference, category), category);
                        }
                    }
                }
            }

            return writer.ToArray();
        }

        public int[] Decode(byte[] encoded, int width, int height, int samplePrecision, int selectionValue)
        {
            return DecodeInterleaved(encoded, width, height, componentCount: 1, samplePrecision, selectionValue);
        }

        public int[] DecodeInterleaved(
            byte[] encoded,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int selectionValue)
        {
            ValidateDimensions(width, height, samplePrecision);
            ValidateComponentCount(componentCount);
            return DecodeInterleaved(
                encoded,
                width,
                height,
                componentCount,
                samplePrecision,
                selectionValue,
                new int[width * height * componentCount]);
        }

        public int[] DecodeInterleaved(
            byte[] encoded,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int selectionValue,
            int[] samples)
        {
            return DecodeInterleaved(
                encoded,
                width,
                height,
                componentCount,
                samplePrecision,
                selectionValue,
                samples,
                restartInterval: 0);
        }

        internal int[] DecodeInterleaved(
            byte[] encoded,
            int width,
            int height,
            int componentCount,
            int samplePrecision,
            int selectionValue,
            int[] samples,
            int restartInterval)
        {
            var componentIndices = new int[componentCount];
            var huffmanTables = new JpegHuffmanTable[componentCount];
            for (var component = 0; component < componentCount; component++)
            {
                componentIndices[component] = component;
                huffmanTables[component] = _table;
            }

            return DecodeInterleavedComponents(
                new ArraySegment<byte>(encoded ?? throw new ArgumentNullException(nameof(encoded))),
                width,
                height,
                componentCount,
                componentIndices,
                huffmanTables,
                samplePrecision,
                selectionValue,
                samples,
                restartInterval);
        }

        internal static int[] DecodeInterleavedComponents(
            ArraySegment<byte> encoded,
            int width,
            int height,
            int frameComponentCount,
            int[] componentIndices,
            JpegHuffmanTable[] huffmanTables,
            int samplePrecision,
            int selectionValue,
            int[] samples,
            int restartInterval)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            if (componentIndices == null)
            {
                throw new ArgumentNullException(nameof(componentIndices));
            }

            if (huffmanTables == null)
            {
                throw new ArgumentNullException(nameof(huffmanTables));
            }

            ValidateDimensions(width, height, samplePrecision);
            ValidateComponentCount(frameComponentCount);
            if (componentIndices.Length == 0 || componentIndices.Length != huffmanTables.Length)
            {
                throw CreateException("JPEG lossless scan component and Huffman table mappings do not match.");
            }

            for (var scanComponent = 0; scanComponent < componentIndices.Length; scanComponent++)
            {
                if (componentIndices[scanComponent] < 0 || componentIndices[scanComponent] >= frameComponentCount)
                {
                    throw CreateException($"JPEG lossless scan component index {componentIndices[scanComponent]} is outside the frame component range.");
                }

                if (huffmanTables[scanComponent] == null)
                {
                    throw CreateException($"JPEG lossless scan component {scanComponent} is missing its DC Huffman table.");
                }
            }

            var sampleCount = width * height * frameComponentCount;
            if (samples.Length < sampleCount)
            {
                throw CreateException($"JPEG lossless scan sample workspace {samples.Length} is smaller than expected length {sampleCount}.");
            }

            var reader = new JpegEntropyBitReader(encoded, readAhead: restartInterval == 0);
            if (restartInterval == 0)
            {
                DecodeWithoutRestarts(reader, width, height, frameComponentCount, componentIndices, huffmanTables,
                    samplePrecision, selectionValue, samples);
                return samples;
            }

            var mcuCount = width * height;
            var mcuIndex = 0;
            var restartIndex = 0;
            var restartStartMcu = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    for (var scanComponent = 0; scanComponent < componentIndices.Length; scanComponent++)
                    {
                        var component = componentIndices[scanComponent];
                        var difference = huffmanTables[scanComponent].DecodeLosslessDifference(reader, samplePrecision);
                        var prediction = PredictInterleaved(
                            samples,
                            width,
                            frameComponentCount,
                            x,
                            y,
                            component,
                            samplePrecision,
                            selectionValue,
                            restartStartMcu);
                        var sample = NormalizeSample(prediction + difference, samplePrecision);
                        ValidateSample(sample, samplePrecision);
                        samples[GetInterleavedIndex(width, frameComponentCount, x, y, component)] = sample;
                    }

                    mcuIndex++;
                    if (restartInterval > 0
                        && mcuIndex < mcuCount
                        && mcuIndex % restartInterval == 0)
                    {
                        byte marker;
                        try
                        {
                            marker = reader.ReadRestartMarker();
                        }
                        catch (DicomCodecException exception)
                        {
                            throw CreateException($"JPEG Lossless restart marker at MCU {mcuIndex} could not be read: {exception.Message}");
                        }

                        var expectedMarker = (byte)(JpegMarker.RST0 + restartIndex);
                        if (marker != expectedMarker)
                        {
                            throw CreateException(
                                $"JPEG Lossless restart marker sequence at MCU {mcuIndex} expected RST{restartIndex} but found RST{marker - JpegMarker.RST0}.");
                        }

                        restartStartMcu = mcuIndex;
                        restartIndex = (restartIndex + 1) & 7;
                    }
                }
            }

            return samples;
        }

        private static void DecodeWithoutRestarts(JpegEntropyBitReader reader, int width, int height, int componentCount,
            int[] componentIndices, JpegHuffmanTable[] huffmanTables, int precision, int selectionValue, int[] samples)
        {
            if (componentCount == 1 && componentIndices.Length == 1 && (selectionValue == 1 || selectionValue == 2))
            {
                DecodeMonochrome(reader, huffmanTables[0], samples, width, height, precision, selectionValue);
                return;
            }

            var stride = width * componentCount;
            var midpoint = 1 << (precision - 1);
            var maximum = (midpoint << 1) - 1;
            if (componentCount == 3 && componentIndices.Length == 3 && (selectionValue == 1 || selectionValue == 2)
                && componentIndices[0] == 0 && componentIndices[1] == 1 && componentIndices[2] == 2)
            {
                DecodeRgb(reader, huffmanTables, samples, stride, height, precision, selectionValue);
                return;
            }

            var offset = 0;
            for (var row = 0; row < height; row++)
            {
                for (var column = 0; column < width; column++, offset += componentCount)
                {
                    for (var scanComponent = 0; scanComponent < componentIndices.Length; scanComponent++)
                    {
                        var index = offset + componentIndices[scanComponent];
                        var prediction = PredictWithoutRestarts(samples, index, stride, componentCount, row == 0,
                            column == 0, midpoint, selectionValue);
                        var difference = huffmanTables[scanComponent].DecodeLosslessDifference(reader, precision);
                        samples[index] = ReconstructSample(prediction + difference, precision, maximum);
                    }
                }
            }
        }

        private static void DecodeRgb(JpegEntropyBitReader reader, JpegHuffmanTable[] tables,
            int[] samples, int stride, int height, int precision, int selectionValue)
        {
            var firstTable = tables[0];
            var secondTable = tables[1];
            var thirdTable = tables[2];
            var firstDifferences = firstTable.GetLosslessDifferences(precision);
            var secondDifferences = secondTable.GetLosslessDifferences(precision);
            var thirdDifferences = thirdTable.GetLosslessDifferences(precision);
            var bits = reader.BufferedBits;
            var available = reader.BufferedBitCount;
            var first = 1 << (precision - 1);
            var second = first;
            var third = first;
            var maximum = (first << 1) - 1;
            for (var row = 0; row < height; row++)
            {
                var start = row * stride;
                if (row != 0)
                {
                    var previous = start - stride;
                    first = samples[previous];
                    second = samples[previous + 1];
                    third = samples[previous + 2];
                }

                var end = start + stride;
                var above = row != 0 && selectionValue == 2;
                for (var index = start; index < end; index += 3)
                {
                    if (above)
                    {
                        var previous = index - stride;
                        first = samples[previous];
                        second = samples[previous + 1];
                        third = samples[previous + 2];
                    }

                    first = ReconstructSample(first + firstTable.DecodeLosslessDifference(reader, firstDifferences, precision, ref bits, ref available), precision, maximum);
                    second = ReconstructSample(second + secondTable.DecodeLosslessDifference(reader, secondDifferences, precision, ref bits, ref available), precision, maximum);
                    third = ReconstructSample(third + thirdTable.DecodeLosslessDifference(reader, thirdDifferences, precision, ref bits, ref available), precision, maximum);
                    samples[index] = first;
                    samples[index + 1] = second;
                    samples[index + 2] = third;
                }
            }

            reader.SetBufferedBits(bits, available);
        }

        private static void DecodeMonochrome(JpegEntropyBitReader reader, JpegHuffmanTable table, int[] samples,
            int width, int height, int precision, int selectionValue)
        {
            var midpoint = 1 << (precision - 1);
            var maximum = (midpoint << 1) - 1;
            var previousRowStart = midpoint;
            var differences = table.GetLosslessDifferences(precision);
            var singleBitZero = table.GetZeroCode(out var zero) == 1 && zero == 0;
            var bits = reader.BufferedBits;
            var available = reader.BufferedBitCount;
            for (var row = 0; row < height; row++)
            {
                var start = row * width;
                var end = start + width;
                var sample = ReconstructSample(previousRowStart + table.DecodeLosslessDifference(reader, differences, precision, ref bits, ref available), precision, maximum);
                samples[start] = sample;
                previousRowStart = sample;
                if (row == 0 || selectionValue == 1)
                {
                    for (var index = start + 1; index < end; index++)
                    {
                        var run = ZeroDifferenceRun(singleBitZero, bits, available, end - index);
                        if (run != 0)
                        {
                            samples.AsSpan(index, run).Fill(sample);
                            bits <<= run;
                            available -= run;
                            index += run - 1;
                            continue;
                        }
                        sample = ReconstructSample(sample + table.DecodeLosslessDifference(reader, differences, precision, ref bits, ref available), precision, maximum);
                        samples[index] = sample;
                    }
                }
                else
                {
                    for (var index = start + 1; index < end; index++)
                    {
                        var run = ZeroDifferenceRun(singleBitZero, bits, available, end - index);
                        if (run != 0)
                        {
                            Array.Copy(samples, index - width, samples, index, run);
                            bits <<= run;
                            available -= run;
                            index += run - 1;
                            continue;
                        }
                        var prediction = samples[index - width];
                        samples[index] = ReconstructSample(prediction + table.DecodeLosslessDifference(reader, differences, precision, ref bits, ref available), precision, maximum);
                    }
                }
            }
            reader.SetBufferedBits(bits, available);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ZeroDifferenceRun(bool singleBitZero, ulong bits, int available, int remaining)
        {
            if (!singleBitZero || bits >> 56 != 0 || available < 8 || remaining < 8)
            {
                return 0;
            }

            if (bits >> 32 == 0 && available >= 32 && remaining >= 32)
            {
                return 32;
            }
            return bits >> 48 == 0 && available >= 16 && remaining >= 16 ? 16 : 8;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ReconstructSample(int sample, int precision, int maximum)
        {
            if ((uint)sample > (uint)maximum)
            {
                sample = NormalizeSample(sample, precision);
                ValidateSample(sample, precision);
            }

            return sample;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int PredictWithoutRestarts(int[] samples, int index, int stride, int componentCount,
            bool firstRow, bool firstColumn, int midpoint, int selectionValue)
        {
            if (firstColumn)
            {
                return firstRow ? midpoint : samples[index - stride];
            }

            var left = samples[index - componentCount];
            if (firstRow || selectionValue == 1)
            {
                return left;
            }

            return JpegLosslessPredictor.Predict(selectionValue, left, samples[index - stride],
                samples[index - stride - componentCount]);
        }

        private static JpegHuffmanTable CreateDefaultHuffmanTable()
        {
            var counts = new byte[16];
            counts[7] = 17;

            var values = new byte[17];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = (byte)index;
            }

            return JpegHuffmanTable.Build(counts, values);
        }

        private static int PredictInterleaved(
            int[] samples,
            int width,
            int componentCount,
            int x,
            int y,
            int component,
            int samplePrecision,
            int selectionValue,
            int restartStartMcu = 0)
        {
            var mcuIndex = y * width + x;
            var hasLeft = x > 0 && mcuIndex - 1 >= restartStartMcu;
            var hasAbove = y > 0 && mcuIndex - width >= restartStartMcu;
            if (!hasLeft && !hasAbove)
            {
                return 1 << (samplePrecision - 1);
            }

            var sampleIndex = mcuIndex * componentCount + component;
            if (hasLeft && (!hasAbove || selectionValue == 1))
            {
                return samples[sampleIndex - componentCount];
            }

            var aboveIndex = sampleIndex - width * componentCount;
            var above = samples[aboveIndex];
            if (!hasLeft || selectionValue == 2)
            {
                return above;
            }

            var left = samples[sampleIndex - componentCount];
            var hasUpperLeft = mcuIndex - width - 1 >= restartStartMcu;
            var upperLeft = hasUpperLeft
                ? samples[aboveIndex - componentCount]
                : 0;
            return JpegLosslessPredictor.Predict(selectionValue, left, above, upperLeft);
        }

        private static int GetInterleavedIndex(int width, int componentCount, int x, int y, int component)
        {
            return ((y * width) + x) * componentCount + component;
        }

        private static int GetCategory(int difference)
        {
            var magnitude = Math.Abs(difference);
            var category = 0;
            while (magnitude > 0)
            {
                category++;
                magnitude >>= 1;
            }

            return category;
        }

        private static int NormalizeDifferenceForEntropy(int difference, int samplePrecision)
        {
            // libijg16 stores lossless differences in a signed 16-bit JDIFF row.
            // At 16-bit precision, preserve that two's-complement wrap before
            // deriving the Huffman category and amplitude bits.
            return samplePrecision == 16 ? unchecked((short)difference) : difference;
        }

        private static int EncodeMagnitude(int difference, int category)
        {
            if (difference >= 0)
            {
                return difference;
            }

            return difference + ((1 << category) - 1);
        }

        private static int NormalizeSample(int sample, int samplePrecision)
        {
            var modulus = 1 << samplePrecision;
            if (sample < 0)
            {
                return sample + modulus;
            }

            if (sample >= modulus)
            {
                return sample - modulus;
            }

            return sample;
        }

        private static void ValidateShape(int[] samples, int width, int height, int samplePrecision, int expectedLength)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            ValidateDimensions(width, height, samplePrecision);
            if (samples.Length < expectedLength)
            {
                throw CreateException($"JPEG lossless scan sample count {samples.Length} is smaller than expected length {expectedLength}.");
            }
        }

        private static void ValidateDimensions(int width, int height, int samplePrecision)
        {
            if (width <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width));
            }

            if (height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(height));
            }

            if (samplePrecision < 1 || samplePrecision > 16)
            {
                throw CreateException($"JPEG lossless scan sample precision {samplePrecision} is not supported.");
            }
        }

        private static void ValidateComponentCount(int componentCount)
        {
            if (componentCount != 1 && componentCount != 3)
            {
                throw CreateException($"JPEG lossless scan component count {componentCount} is not supported.");
            }
        }

        private static void ValidateSample(int sample, int samplePrecision)
        {
            var maximum = (1 << samplePrecision) - 1;
            if (sample < 0 || sample > maximum)
            {
                throw CreateException($"JPEG lossless scan sample {sample} is outside the valid range 0..{maximum}.");
            }
        }

        private static DicomCodecException CreateException(string message)
        {
            return new DicomCodecException(message);
        }
    }
}

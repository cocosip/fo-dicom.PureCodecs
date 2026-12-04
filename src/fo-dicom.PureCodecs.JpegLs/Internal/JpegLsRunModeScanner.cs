using System;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsRunModeScanner
    {
        private static readonly int[] RunIndexBitCounts =
        {
            0, 0, 0, 0, 1, 1, 1, 1,
            2, 2, 2, 2, 3, 3, 3, 3,
            4, 4, 5, 5, 6, 6, 7, 7,
            8, 9, 10, 11, 12, 13, 14, 15,
        };

        private readonly JpegLsTraits _traits;

        public JpegLsRunModeScanner(JpegLsTraits traits)
            : this(traits, null)
        {
        }

        public JpegLsRunModeScanner(JpegLsTraits traits, JpegLsRunModeContext[]? runInterruptionContexts)
        {
            _traits = traits;
            RunInterruptionContexts = runInterruptionContexts ?? new[]
            {
                new JpegLsRunModeContext(0, traits.Range),
                new JpegLsRunModeContext(1, traits.Range),
            };
        }

        public JpegLsRunModeContext[] RunInterruptionContexts { get; }

        public int RunIndex { get; private set; }

        public void EncodeRunLength(JpegLsGolombCodeWriter writer, int runLength, bool endOfLine)
        {
            while (runLength >= (1 << RunIndexBitCounts[RunIndex]))
            {
                writer.WriteBit(1);
                runLength -= 1 << RunIndexBitCounts[RunIndex];
                IncrementRunIndex();
            }

            if (endOfLine)
            {
                if (runLength != 0)
                {
                    writer.WriteBit(1);
                }

                return;
            }

            writer.WriteBits(runLength, RunIndexBitCounts[RunIndex] + 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int DecodeRunLength(JpegLsGolombCodeReader reader, int remainingInLine)
        {
            reader.GetCache(out var cache, out var remaining);
            var length = DecodeRunLength(reader, remainingInLine, ref cache, ref remaining);
            reader.SetCache(cache, remaining);
            return length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeRunLength(JpegLsGolombCodeReader reader, int remainingInLine, ref ulong cache, ref int remaining)
        {
            if (reader.ReadBit(ref cache, ref remaining) == 0)
            {
                var bits = RunIndexBitCounts[RunIndex];
                var length = bits == 0 ? 0 : reader.ReadBits(bits, ref cache, ref remaining);
                return length <= remainingInLine ? length : throw new InvalidOperationException("JPEG-LS run length exceeds the remaining line length.");
            }
            reader.SetCache(cache, remaining);
            var result = DecodeRunLengthAfterOne(reader, remainingInLine);
            reader.GetCache(out cache, out remaining);
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int DecodeRunLengthAfterOne(JpegLsGolombCodeReader reader, int remainingInLine)
        {
            var runLength = 0;
            var runIndex = RunIndex;
            do
            {
                var step = 1 << RunIndexBitCounts[runIndex];
                var count = Math.Min(step, remainingInLine - runLength);
                runLength += count;
                if (count == step && runIndex < 31)
                {
                    runIndex++;
                }

                if (runLength >= remainingInLine)
                {
                    RunIndex = runIndex;
                    return remainingInLine;
                }
            }
            while (reader.ReadBit() == 1);

            RunIndex = runIndex;
            return runLength + ReadRunRemainder(reader, remainingInLine - runLength, RunIndexBitCounts[runIndex]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ReadRunRemainder(JpegLsGolombCodeReader reader, int remainingInLine, int bitCount)
        {
            var runLength = bitCount == 0 ? 0 : reader.ReadBits(bitCount);
            return runLength > remainingInLine
                ? throw new InvalidOperationException("JPEG-LS run length exceeds the remaining line length.")
                : runLength;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EncodeRunInterruption(JpegLsGolombCodeWriter writer, JpegLsRunModeContext context, int errorValue)
        {
            var parameter = context.GetGolombParameter();
            var map = context.ComputeMap(errorValue, parameter);
            var mappedError = 2 * Math.Abs(errorValue) - (ReferenceEquals(context, RunInterruptionContexts[1]) ? 1 : 0);
            if (map)
            {
                mappedError--;
            }

            writer.EncodeMappedValue(parameter, mappedError, _traits.Limit - RunIndexBitCounts[RunIndex] - 1, _traits.QuantizedBitsPerPixel);
            context.Update(errorValue, mappedError, _traits.ResetThreshold);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int DecodeRunInterruption(JpegLsGolombCodeReader reader, JpegLsRunModeContext context)
        {
            reader.GetCache(out var cache, out var remaining);
            var error = DecodeRunInterruption(reader, context, ref cache, ref remaining);
            reader.SetCache(cache, remaining);
            return error;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeRunInterruption(JpegLsGolombCodeReader reader, JpegLsRunModeContext context, ref ulong cache, ref int remaining)
        {
            var parameter = context.GetGolombParameter();
            var runInterruptionType = ReferenceEquals(context, RunInterruptionContexts[1]) ? 1 : 0;
            var mapped = reader.DecodeMappedValue(parameter, _traits.Limit - RunIndexBitCounts[RunIndex] - 1, _traits.QuantizedBitsPerPixel, ref cache, ref remaining);
            var errorValue = context.ComputeErrorValue(mapped + runInterruptionType, parameter);
            context.Update(errorValue, mapped, _traits.ResetThreshold);
            return errorValue;
        }

        public void DecrementRunIndex()
        {
            if (RunIndex > 0)
            {
                RunIndex--;
            }
        }

        private void IncrementRunIndex()
        {
            if (RunIndex < RunIndexBitCounts.Length - 1)
            {
                RunIndex++;
            }
        }
    }
}

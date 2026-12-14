using System;
using System.Buffers;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal static class Jpeg2000StandardWavelet
    {
        public static int[] Forward53Classic(int[] samples, int width, int height, int levels, int x0, int y0)
        {
            return Forward53Core(samples, width, height, levels, x0, y0);
        }

        public static int[] Forward53HighThroughput(int[] samples, int width, int height, int levels, int x0, int y0)
        {
            return Forward53Core(samples, width, height, levels, x0, y0);
        }

        public static void Inverse53Classic(int[] data, int width, int height, int levels, int x0, int y0)
        {
            Inverse53Core(data, width, height, levels, x0, y0, highThroughput: false);
        }

        public static void Inverse53HighThroughput(int[] data, int width, int height, int levels, int x0, int y0)
        {
            Inverse53Core(data, width, height, levels, x0, y0, highThroughput: true);
        }

        private static int[] Forward53Core(int[] samples, int width, int height, int levels, int x0, int y0)
        {
            if (samples == null || samples.Length != width * height)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 reversible wavelet transform dimensions are invalid.");
            }

            var data = new int[samples.Length];
            Buffer.BlockCopy(samples, 0, data, 0, samples.Length * sizeof(int));
            Forward53InPlace(data, width, height, levels, x0, y0);
            return data;
        }

        internal static void Forward53InPlace(int[] data, int width, int height, int levels, int x0, int y0)
        {
            if (data == null || data.Length < checked(width * height))
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 reversible wavelet transform dimensions are invalid.");
            }

            var currentWidth = width;
            var currentHeight = height;
            var currentX0 = x0;
            var currentY0 = y0;
            for (var level = 0; level < levels; level++)
            {
                if (currentWidth <= 1 && currentHeight <= 1)
                {
                    break;
                }

                Forward53_2D(
                    data,
                    currentWidth,
                    currentHeight,
                    width,
                    Jpeg2000StandardGeometry.IsEven(currentX0),
                    Jpeg2000StandardGeometry.IsEven(currentY0));
                currentWidth = Jpeg2000StandardGeometry.SplitLength(
                    currentWidth,
                    Jpeg2000StandardGeometry.IsEven(currentX0));
                currentHeight = Jpeg2000StandardGeometry.SplitLength(
                    currentHeight,
                    Jpeg2000StandardGeometry.IsEven(currentY0));
                currentX0 = (currentX0 + 1) >> 1;
                currentY0 = (currentY0 + 1) >> 1;
            }

        }

        private static void Inverse53Core(int[] data, int width, int height, int levels, int x0, int y0, bool highThroughput)
        {
            var levelWidths = new int[levels + 1];
            var levelHeights = new int[levels + 1];
            var levelX0 = new int[levels + 1];
            var levelY0 = new int[levels + 1];
            levelWidths[0] = width;
            levelHeights[0] = height;
            levelX0[0] = x0;
            levelY0[0] = y0;

            for (var level = 1; level <= levels; level++)
            {
                levelWidths[level] = Jpeg2000StandardGeometry.SplitLength(
                    levelWidths[level - 1],
                    Jpeg2000StandardGeometry.IsEven(levelX0[level - 1]));
                levelHeights[level] = Jpeg2000StandardGeometry.SplitLength(
                    levelHeights[level - 1],
                    Jpeg2000StandardGeometry.IsEven(levelY0[level - 1]));
                levelX0[level] = (levelX0[level - 1] + 1) >> 1;
                levelY0[level] = (levelY0[level - 1] + 1) >> 1;
            }

            for (var level = levels - 1; level >= 0; level--)
            {
                Inverse53_2D(
                    data,
                    levelWidths[level],
                    levelHeights[level],
                    width,
                    Jpeg2000StandardGeometry.IsEven(levelX0[level]),
                    Jpeg2000StandardGeometry.IsEven(levelY0[level]),
                    highThroughput);
            }
        }

        private static void Forward53_2D(int[] data, int width, int height, int stride, bool evenRow, bool evenColumn)
        {
            if (evenColumn && height > 1 && width >= 32)
            {
                var work = ArrayPool<int>.Shared.Rent(width * height);
                try
                {
                    var lowRows = (height + 1) >> 1;
                    var highRows = height >> 1;
                    for (var y = 0; y < highRows; y++)
                    {
                        var evenOffset = 2 * y * stride;
                        var even = data.AsSpan(evenOffset, width);
                        var odd = data.AsSpan(evenOffset + stride, width);
                        var high = work.AsSpan((lowRows + y) * width, width);
                        if (2 * y + 2 == height)
                        {
                            for (var x = 0; x < high.Length; x++)
                                high[x] = odd[x] - even[x];
                        }
                        else
                        {
                            var next = data.AsSpan(evenOffset + 2 * stride, width);
                            for (var x = 0; x < high.Length; x++)
                                high[x] = odd[x] - ((even[x] + next[x]) >> 1);
                        }
                    }

                    for (var y = 0; y < lowRows; y++)
                    {
                        var even = data.AsSpan(2 * y * stride, width);
                        var low = work.AsSpan(y * width, width);
                        var prior = work.AsSpan((lowRows + Math.Max(0, y - 1)) * width, width);
                        var next = work.AsSpan((lowRows + Math.Min(y, highRows - 1)) * width, width);
                        for (var x = 0; x < low.Length; x++)
                            low[x] = even[x] + ((prior[x] + next[x] + 2) >> 2);
                    }

                    for (var y = 0; y < height; y++)
                        Forward53_1D(work.AsSpan(y * width, width), data.AsSpan(y * stride, width), evenRow);

                }
                finally { ArrayPool<int>.Shared.Return(work); }
                return;
            }
            if (height > 1)
            {
                var column = new int[height];
                var result = new int[height];
                for (var x = 0; x < width; x++)
                {
                    for (var y = 0; y < height; y++)
                    {
                        column[y] = data[(y * stride) + x];
                    }

                    Forward53_1D(column, result, evenColumn);
                    for (var y = 0; y < height; y++)
                    {
                        data[(y * stride) + x] = result[y];
                    }
                }
            }

            if (width > 1)
            {
                var result = new int[width];
                for (var y = 0; y < height; y++)
                {
                    var row = data.AsSpan(y * stride, width);
                    Forward53_1D(row, result, evenRow);
                    result.AsSpan().CopyTo(row);
                }
            }
        }

        private static void Inverse53_2D(int[] data, int width, int height, int stride, bool evenRow, bool evenColumn, bool highThroughput)
        {
            if (evenColumn && height > 1 && width >= 32)
            {
                var work = ArrayPool<int>.Shared.Rent(width * height);
                try
                {
                    for (var y = 0; y < height; y++)
                        Inverse53_1D(data.AsSpan(y * stride, width), work.AsSpan(y * width, width), evenRow);

                    if (highThroughput)
                    {
                        ReconstructHighThroughputColumns(data, work, width, height, stride);
                        return;
                    }

                    var lowRows = (height + 1) >> 1;
                    var highRows = height >> 1;
                    for (var y = 0; y < lowRows; y++)
                    {
                        var even = data.AsSpan(2 * y * stride, width);
                        var low = work.AsSpan(y * width, width);
                        var prior = (lowRows + Math.Max(0, y - 1)) * width;
                        var next = (lowRows + Math.Min(y, highRows - 1)) * width;
                        var nextHigh = work.AsSpan(next, width);
                        if (prior == next)
                        {
                            for (var x = 0; x < even.Length; x++)
                                even[x] = low[x] - ((nextHigh[x] + 1) >> 1);
                        }
                        else
                        {
                            var priorHigh = work.AsSpan(prior, width);
                            for (var x = 0; x < even.Length; x++)
                                even[x] = low[x] - ((priorHigh[x] + nextHigh[x] + 2) >> 2);
                        }
                    }

                    for (var y = 0; y < highRows; y++)
                    {
                        var evenOffset = 2 * y * stride;
                        var even = data.AsSpan(evenOffset, width);
                        var odd = data.AsSpan(evenOffset + stride, width);
                        var high = work.AsSpan((lowRows + y) * width, width);
                        if (2 * y + 2 == height)
                        {
                            for (var x = 0; x < odd.Length; x++)
                                odd[x] = high[x] + even[x];
                        }
                        else
                        {
                            var next = data.AsSpan(evenOffset + 2 * stride, width);
                            for (var x = 0; x < odd.Length; x++)
                                odd[x] = high[x] + ((even[x] + next[x]) >> 1);
                        }
                    }

                }
                finally { ArrayPool<int>.Shared.Return(work); }
                return;
            }
            if (width > 1)
            {
                var result = new int[width];
                for (var y = 0; y < height; y++)
                {
                    var row = data.AsSpan(y * stride, width);
                    Inverse53_1D(row, result, evenRow);
                    result.AsSpan().CopyTo(row);
                }
            }

            if (height > 1)
            {
                var column = new int[height];
                var result = new int[height];
                for (var x = 0; x < width; x++)
                {
                    for (var y = 0; y < height; y++)
                    {
                        column[y] = data[(y * stride) + x];
                    }

                    Inverse53_1D(column, result, evenColumn);
                    for (var y = 0; y < height; y++)
                    {
                        data[(y * stride) + x] = result[y];
                    }
                }
            }
        }

        private static void ReconstructHighThroughputColumns(int[] data, int[] work, int width, int height, int stride)
        {
            var lowRows = (height + 1) >> 1;
            var highRows = height >> 1;
            var even = data.AsSpan(0, width);
            var low = work.AsSpan(0, width);
            var high = work.AsSpan(lowRows * width, width);
            for (var x = 0; x < even.Length; x++)
            {
                even[x] = low[x] - ((high[x] + 1) >> 1);
            }

            for (var y = 0; y < highRows - 1; y++)
            {
                var odd = data.AsSpan((2 * y + 1) * stride, width);
                var nextEven = data.AsSpan((2 * y + 2) * stride, width);
                var nextLow = work.AsSpan((y + 1) * width, width);
                var nextHigh = work.AsSpan((lowRows + y + 1) * width, width);
                for (var x = 0; x < odd.Length; x++)
                {
                    var restored = nextLow[x] - ((high[x] + nextHigh[x] + 2) >> 2);
                    nextEven[x] = restored;
                    odd[x] = high[x] + ((even[x] + restored) >> 1);
                }

                even = nextEven;
                high = nextHigh;
            }

            var lastOdd = data.AsSpan((2 * highRows - 1) * stride, width);
            if (lowRows == highRows)
            {
                for (var x = 0; x < lastOdd.Length; x++)
                {
                    lastOdd[x] = high[x] + even[x];
                }
            }
            else
            {
                var lastEven = data.AsSpan((height - 1) * stride, width);
                var lastLow = work.AsSpan((lowRows - 1) * width, width);
                for (var x = 0; x < lastOdd.Length; x++)
                {
                    var restored = lastLow[x] - ((high[x] + 1) >> 1);
                    lastEven[x] = restored;
                    lastOdd[x] = high[x] + ((even[x] + restored) >> 1);
                }
            }
        }

        private static void Inverse53_1D(ReadOnlySpan<int> data, Span<int> output, bool even)
        {
            var length = data.Length;
            if (even)
            {
                if (length <= 1)
                {
                    if (length == 1) { output[0] = data[0]; }
                    return;
                }

                var sn = (length + 1) >> 1;
                var s1n = data[0];
                var d1n = data[sn];
                var s0n = s1n - ((d1n + 1) >> 1);
                var i = 0;
                var j = 1;
                for (; i < length - 3; i += 2, j++)
                {
                    var d1c = d1n;
                    var s0c = s0n;
                    s1n = data[j];
                    d1n = data[sn + j];
                    s0n = s1n - ((d1c + d1n + 2) >> 2);
                    output[i] = s0c;
                    output[i + 1] = d1c + ((s0c + s0n) >> 1);
                }

                output[i] = s0n;
                if ((length & 1) != 0)
                {
                    output[length - 1] = data[(length - 1) >> 1] - ((d1n + 1) >> 1);
                    output[length - 2] = d1n + ((s0n + output[length - 1]) >> 1);
                }
                else
                {
                    output[length - 1] = d1n + s0n;
                }

                return;
            }

            if (length == 1)
            {
                output[0] = data[0] / 2;
                return;
            }

            if (length == 2)
            {
                var out1 = data[0] - ((data[1] + 1) >> 1);
                var out0 = data[1] + out1;
                output[0] = out0;
                output[1] = out1;
                return;
            }

            var lowCount = length >> 1;
            var s1 = data[lowCount + 1];
            var dc = data[0] - ((data[lowCount] + s1 + 2) >> 2);
            output[0] = data[lowCount] + dc;
            var limit = length - 2 - ((length & 1) == 0 ? 1 : 0);
            var outputIndex = 1;
            var lowIndex = 1;
            for (; outputIndex < limit; outputIndex += 2, lowIndex++)
            {
                var s2 = data[lowCount + lowIndex + 1];
                var dn = data[lowIndex] - ((s1 + s2 + 2) >> 2);
                output[outputIndex] = dc;
                output[outputIndex + 1] = s1 + ((dn + dc) >> 1);
                dc = dn;
                s1 = s2;
            }

            output[outputIndex] = dc;
            if ((length & 1) == 0)
            {
                var dn = data[(length >> 1) - 1] - ((s1 + 1) >> 1);
                output[length - 2] = s1 + ((dn + dc) >> 1);
                output[length - 1] = dn;
            }
            else
            {
                output[length - 1] = s1 + dc;
            }

        }

        private static void Forward53_1D(ReadOnlySpan<int> data, Span<int> output, bool even)
        {
            var length = data.Length;
            if (even)
            {
                if (length <= 1)
                {
                    if (length == 1) { output[0] = data[0]; }
                    return;
                }

                var sn = (length + 1) >> 1;
                var evenSample = data[0];
                var previousHigh = length == 2
                    ? data[1] - evenSample
                    : data[1] - ((evenSample + data[2]) >> 1);
                output[sn] = previousHigh;
                output[0] = evenSample + ((previousHigh + previousHigh + 2) >> 2);
                for (var i = 1; i < sn - 1; i++)
                {
                    evenSample = data[2 * i];
                    var high = data[2 * i + 1] - ((evenSample + data[2 * i + 2]) >> 1);
                    output[sn + i] = high;
                    output[i] = evenSample + ((previousHigh + high + 2) >> 2);
                    previousHigh = high;
                }

                if ((length & 1) != 0)
                {
                    output[sn - 1] = data[length - 1] + ((previousHigh + previousHigh + 2) >> 2);
                }
                else if (length > 2)
                {
                    evenSample = data[length - 2];
                    var high = data[length - 1] - evenSample;
                    output[length - 1] = high;
                    output[sn - 1] = evenSample + ((previousHigh + high + 2) >> 2);
                }

                return;
            }

            if (length == 1)
            {
                output[0] = data[0] * 2;
                return;
            }

            var lowCount = length >> 1;
            var highCount = length - lowCount;
            output[lowCount] = data[0] - data[1];
            var index = 1;
            for (; index < lowCount; index++)
            {
                output[lowCount + index] = data[2 * index] - ((data[(2 * index) + 1] + data[(2 * (index - 1)) + 1]) >> 1);
            }

            if ((length & 1) != 0)
            {
                output[lowCount + index] = data[2 * index] - data[(2 * (index - 1)) + 1];
            }

            for (index = 0; index < highCount - 1; index++)
            {
                output[index] = data[(2 * index) + 1] + ((output[lowCount + index] + output[lowCount + index + 1] + 2) >> 2);
            }

            if ((length & 1) == 0)
            {
                output[index] = data[(2 * index) + 1] + ((output[lowCount + index] + output[lowCount + index] + 2) >> 2);
            }

        }
    }
}

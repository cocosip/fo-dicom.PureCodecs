using System;
using System.Numerics;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal static class Jpeg2000StandardIrreversibleWavelet
    {
        private const float Alpha97 = -1.586134342f;
        private const float Beta97 = -0.052980118f;
        private const float Gamma97 = 0.882911075f;
        private const float Delta97 = 0.443506852f;
        private const float K97 = 1.230174105f;
        private const float InvK97 = (float)(1.0 / 1.230174105);
        private const double Alpha97Inverse = -1.586134342;
        private const double Beta97Inverse = -0.052980118;
        private const double Gamma97Inverse = 0.882911075;
        private const double Delta97Inverse = 0.443506852;
        private const double InvK97Inverse = 0.812893066;
        private const double OpenJpegTwoInvK97 = 1.625732422;
        private const float InvK97InverseSingle = 0.812893066f;
        private const float OpenJpegTwoInvK97Single = 1.625732422f;
        private const float Alpha97InverseSingle = -1.586134342f;
        private const float Beta97InverseSingle = -0.052980118f;
        private const float Gamma97InverseSingle = 0.882911075f;
        private const float Delta97InverseSingle = 0.443506852f;

        public static void Forward97(double[] data, int width, int height, int levels)
        {
            Forward97Core(data, width, height, levels);
        }

        public static void Forward97HighThroughput(double[] data, int width, int height, int levels)
        {
            Forward97Core(data, width, height, levels);
        }

        private static void Forward97Core(double[] data, int width, int height, int levels)
        {
            var single = new float[data.Length];
            for (var i = 0; i < data.Length; i++)
            {
                single[i] = (float)data[i];
            }

            Forward97InPlace(single, width, height, levels);
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = single[i];
            }
        }

        public static void Forward97InPlace(float[] data, int width, int height, int levels)
        {
            Forward97InPlaceCore(data, width, height, levels, fuseLifts: false);
        }

        public static void Forward97HighThroughputInPlace(float[] data, int width, int height, int levels)
        {
            Forward97InPlaceCore(data, width, height, levels, fuseLifts: true);
        }

        private static void Forward97InPlaceCore(float[] data, int width, int height, int levels, bool fuseLifts)
        {
            var currentWidth = width;
            var currentHeight = height;
            for (var level = 0; level < levels; level++)
            {
                if (currentWidth <= 1 && currentHeight <= 1)
                {
                    break;
                }

                Forward97_2D(data, currentWidth, currentHeight, width, fuseLifts);
                currentWidth = (currentWidth + 1) >> 1;
                currentHeight = (currentHeight + 1) >> 1;
            }

        }

        public static void Inverse97(double[] data, int width, int height, int levels)
        {
            Inverse97Core(data, width, height, levels, useOpenJphNormalization: false);
        }

        public static void Inverse97HighThroughput(double[] data, int width, int height, int levels)
        {
            Inverse97Core(data, width, height, levels, useOpenJphNormalization: true);
        }

        private static void Inverse97Core(
            double[] data,
            int width,
            int height,
            int levels,
            bool useOpenJphNormalization)
        {
            var single = new float[data.Length];
            for (var i = 0; i < data.Length; i++)
            {
                single[i] = (float)data[i];
            }

            Inverse97InPlace(single, width, height, levels, useOpenJphNormalization);
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = single[i];
            }
        }

        public static void Inverse97HighThroughputInPlace(float[] data, int width, int height, int levels) =>
            Inverse97InPlace(data, width, height, levels, useOpenJphNormalization: true);

        internal static void Inverse97InPlace(float[] data, int width, int height, int levels, bool useOpenJphNormalization)
        {
            var widths = new int[levels + 1];
            var heights = new int[levels + 1];
            widths[0] = width;
            heights[0] = height;
            for (var i = 1; i <= levels; i++)
            {
                widths[i] = (widths[i - 1] + 1) >> 1;
                heights[i] = (heights[i - 1] + 1) >> 1;
            }

            for (var level = levels - 1; level >= 0; level--)
            {
                Inverse97_2D(data, widths[level], heights[level], width, useOpenJphNormalization);
            }
        }

        private static void Forward97_2D(float[] data, int width, int height, int stride, bool fuseLifts)
        {
            if (height > 1)
            {
                TransformColumns(data, width, height, stride, false, K97, fuseLifts);
            }

            if (width > 1)
            {
                var workspace = new float[width];
                for (var y = 0; y < height; y++)
                {
                    if (fuseLifts)
                    {
                        ForwardHighThroughputRow(data, y * stride, workspace);
                    }
                    else
                    {
                        ForwardLine(data, y * stride, 1, workspace);
                    }
                }

            }
        }

        private static void Forward97_1D(float[] data) =>
            Forward97_1DWithWorkspace(data, new float[data.Length]);

        private static void Forward97_1DWithWorkspace(float[] data, float[] workspace)
        {
            if (data.Length > 1)
            {
                ForwardLine(data, 0, 1, workspace);
            }
        }

        private static void Inverse97_2D(float[] data, int width, int height, int stride, bool useOpenJphNormalization)
        {
            var highScale = useOpenJphNormalization ? InvK97 : OpenJpegTwoInvK97Single;
            if (width > 1)
            {
                var workspace = new float[width];
                if (useOpenJphNormalization)
                {
                    for (var y = 0; y < height; y++)
                    {
                        InverseHighThroughputRow(data, y * stride, workspace);
                    }
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        InverseLine(data, y * stride, 1, workspace, highScale);
                    }
                }
            }

            if (height > 1)
            {
                TransformColumns(data, width, height, stride, true, highScale, useOpenJphNormalization);
            }
        }

        private static void ForwardLine(float[] data, int offset, int stride, float[] bands)
        {
            var low = (bands.Length + 1) / 2;
            var high = bands.Length - low;
            for (var i = 0; i < high; i++)
            {
                bands[i] = data[offset + 2 * i * stride];
                bands[low + i] = data[offset + (2 * i + 1) * stride];
            }

            if (low > high)
            {
                bands[low - 1] = data[offset + 2 * (low - 1) * stride];
            }

            LiftBand(bands, low, high, 0, low, true, Alpha97);
            LiftBand(bands, 0, low, low, high, false, Beta97);
            LiftBand(bands, low, high, 0, low, true, Gamma97);
            LiftBand(bands, 0, low, low, high, false, Delta97);
            ScaleCopy(bands, 0, 1, data, offset, stride, low, InvK97);
            ScaleCopy(bands, low, 1, data, offset + low * stride, stride, high, K97);
        }

        private static void ForwardHighThroughputRow(float[] data, int offset, float[] bands)
        {
            var low = (bands.Length + 1) / 2;
            var high = bands.Length - low;
            var even = data[offset];
            for (var i = 0; i < low - 1; i++)
            {
                var next = data[offset + 2 * i + 2];
                bands[i] = even;
                bands[low + i] = data[offset + 2 * i + 1] + (even + next) * Alpha97;
                even = next;
            }

            bands[low - 1] = even;
            if (low == high)
            {
                bands[low + high - 1] = data[offset + bands.Length - 1] + (even + even) * Alpha97;
            }

            LiftBand(bands, 0, low, low, high, false, Beta97);
            LiftBand(bands, low, high, 0, low, true, Gamma97);
            LiftBand(bands, 0, low, low, high, false, Delta97);
            ScaleCopy(bands, 0, 1, data, offset, 1, low, InvK97);
            ScaleCopy(bands, low, 1, data, offset + low, 1, high, K97);
        }

        private static void InverseLine(float[] data, int offset, int stride, float[] bands, float highScale)
        {
            var low = (bands.Length + 1) / 2;
            var high = bands.Length - low;
            ScaleCopy(data, offset, stride, bands, 0, 1, low, K97);
            ScaleCopy(data, offset + low * stride, stride, bands, low, 1, high, highScale);
            LiftBand(bands, 0, low, low, high, false, -Delta97InverseSingle);
            LiftBand(bands, low, high, 0, low, true, -Gamma97InverseSingle);
            LiftBand(bands, 0, low, low, high, false, -Beta97InverseSingle);
            LiftBand(bands, low, high, 0, low, true, -Alpha97InverseSingle);

            for (var i = 0; i < high; i++)
            {
                data[offset + 2 * i * stride] = bands[i];
                data[offset + (2 * i + 1) * stride] = bands[low + i];
            }

            if (low > high)
            {
                data[offset + 2 * (low - 1) * stride] = bands[low - 1];
            }
        }

        private static void InverseHighThroughputRow(float[] data, int offset, float[] bands)
        {
            var low = (bands.Length + 1) / 2;
            var high = bands.Length - low;
            var even = bands.AsSpan(0, low);
            var odd = bands.AsSpan(low, high);
            ScaleCopy(data, offset, 1, bands, 0, 1, low, K97);
            ScaleCopy(data, offset + low, 1, bands, low, 1, high, InvK97);
            LiftBand(bands, 0, low, low, high, false, -Delta97InverseSingle);
            LiftBand(bands, low, high, 0, low, true, -Gamma97InverseSingle);
            LiftBand(bands, 0, low, low, high, false, -Beta97InverseSingle);

            // Apply the final high-band lift while interleaving the reconstructed row.
            var row = data.AsSpan(offset, bands.Length);
            var interior = low - 1;
            for (var i = 0; i < interior; i++)
            {
                var sample = even[i];
                row[2 * i] = sample;
                row[2 * i + 1] = odd[i] + (sample + even[i + 1]) * -Alpha97InverseSingle;
            }

            row[2 * interior] = even[interior];
            if (low == high)
            {
                row[2 * interior + 1] = odd[interior] + (2 * even[interior]) * -Alpha97InverseSingle;
            }
        }

        private static void ScaleCopy(float[] source, int src, int srcStride, float[] destination, int dst, int dstStride, int count, float scale)
        {
            var i = 0;
            if (Vector.IsHardwareAccelerated && srcStride == 1 && dstStride == 1)
            {
                var factor = new Vector<float>(scale);
                for (; i <= count - Vector<float>.Count; i += Vector<float>.Count)
                {
                    (new Vector<float>(source, src + i) * factor).CopyTo(destination, dst + i);
                }
            }

            for (; i < count; i++)
            {
                destination[dst + i * dstStride] = source[src + i * srcStride] * scale;
            }
        }

        private static void LiftBand(float[] bands, int dst, int count, int src, int neighbors, bool high, float coefficient)
        {
            var i = 0;
            if (!high)
            {
                bands[dst] += (bands[src] + bands[src]) * coefficient;
                i++;
            }

            var end = high ? neighbors - 1 : neighbors;
            var left = high ? src : src - 1;
            if (Vector.IsHardwareAccelerated)
            {
                var factor = new Vector<float>(coefficient);
                for (; i <= end - Vector<float>.Count; i += Vector<float>.Count)
                {
                    var sum = new Vector<float>(bands, left + i) + new Vector<float>(bands, left + i + 1);
                    (new Vector<float>(bands, dst + i) + sum * factor).CopyTo(bands, dst + i);
                }
            }

            for (; i < end; i++)
            {
                bands[dst + i] += (bands[left + i] + bands[left + i + 1]) * coefficient;
            }

            if (i < count)
            {
                bands[dst + i] += (2 * bands[src + neighbors - 1]) * coefficient;
            }
        }

        private static void TransformColumns(float[] data, int width, int height, int stride, bool inverse, float highScale, bool fuseLifts = false)
        {
            var x = 0;
            if (Vector.IsHardwareAccelerated && width >= Vector<float>.Count)
            {
                var stripes = width / Vector<float>.Count;
                TransformColumnStripes(data, height, stride, stripes, inverse, highScale, fuseLifts);
                x = stripes * Vector<float>.Count;
            }

            if (x < width)
            {
                var workspace = new float[height];
                for (; x < width; x++)
                {
                    if (inverse)
                    {
                        InverseLine(data, x, stride, workspace, highScale);
                    }
                    else
                    {
                        ForwardLine(data, x, stride, workspace);
                    }
                }
            }
        }

        private static void TransformColumnStripes(float[] data, int height, int stride, int stripes, bool inverse, float highScale, bool fuseLifts)
        {
            var bands = new Vector<float>[height];
            var low = (height + 1) / 2;
            var high = height - low;
            var lowFactor = new Vector<float>(inverse ? K97 : InvK97);
            var highFactor = new Vector<float>(highScale);
            for (var stripe = 0; stripe < stripes; stripe++)
            {
                var x = stripe * Vector<float>.Count;
                if (inverse)
                {
                    for (var y = 0; y < low; y++)
                    {
                        bands[y] = new Vector<float>(data, y * stride + x) * lowFactor;
                    }

                    for (var y = 0; y < high; y++)
                    {
                        bands[low + y] = new Vector<float>(data, (low + y) * stride + x) * highFactor;
                    }

                    if (fuseLifts)
                    {
                        WriteInverseColumnStripe(data, x, stride, bands, low, high);
                        continue;
                    }

                    LiftColumnBand(bands, 0, low, low, high, false, -Delta97InverseSingle);
                    LiftColumnBand(bands, low, high, 0, low, true, -Gamma97InverseSingle);
                    LiftColumnBand(bands, 0, low, low, high, false, -Beta97InverseSingle);
                    LiftColumnBand(bands, low, high, 0, low, true, -Alpha97InverseSingle);
                    for (var y = 0; y < low; y++)
                    {
                        bands[y].CopyTo(data, 2 * y * stride + x);
                    }

                    for (var y = 0; y < high; y++)
                    {
                        bands[low + y].CopyTo(data, (2 * y + 1) * stride + x);
                    }
                }
                else
                {
                    for (var y = 0; y < low; y++)
                    {
                        bands[y] = new Vector<float>(data, 2 * y * stride + x);
                    }

                    for (var y = 0; y < high; y++)
                    {
                        bands[low + y] = new Vector<float>(data, (2 * y + 1) * stride + x);
                    }

                    if (fuseLifts)
                    {
                        WriteForwardColumnStripe(data, x, stride, bands, low, high);
                        continue;
                    }

                    LiftColumnBand(bands, low, high, 0, low, true, Alpha97);
                    LiftColumnBand(bands, 0, low, low, high, false, Beta97);
                    LiftColumnBand(bands, low, high, 0, low, true, Gamma97);
                    LiftColumnBand(bands, 0, low, low, high, false, Delta97);
                    for (var y = 0; y < low; y++)
                    {
                        (bands[y] * lowFactor).CopyTo(data, y * stride + x);
                    }

                    for (var y = 0; y < high; y++)
                    {
                        (bands[low + y] * highFactor).CopyTo(data, (low + y) * stride + x);
                    }
                }
            }
        }

        private static void WriteForwardColumnStripe(float[] data, int offset, int stride, Vector<float>[] bands, int low, int high)
        {
            var alpha = new Vector<float>(Alpha97);
            var beta = new Vector<float>(Beta97);
            var gamma = new Vector<float>(Gamma97);
            var delta = new Vector<float>(Delta97);
            var lowScale = new Vector<float>(InvK97);
            var highScale = new Vector<float>(K97);
            var even = bands[0];
            var oddAlpha = bands[low] + (even + bands[1 < low ? 1 : 0]) * alpha;
            var evenBeta = even + (oddAlpha + oddAlpha) * beta;
            var previousOddGamma = Vector<float>.Zero;
            var lowOffset = offset;
            var highOffset = offset + low * stride;

            // Keep adjacent rows from each lift until their dependent row is ready.
            for (var y = 1; y < high; y++)
            {
                even = bands[y];
                var nextOddAlpha = bands[low + y] + (even + bands[y + 1 < low ? y + 1 : y]) * alpha;
                var nextEvenBeta = even + (oddAlpha + nextOddAlpha) * beta;
                var oddGamma = oddAlpha + (evenBeta + nextEvenBeta) * gamma;
                var evenDelta = evenBeta + ((y == 1 ? oddGamma : previousOddGamma) + oddGamma) * delta;
                (evenDelta * lowScale).CopyTo(data, lowOffset);
                (oddGamma * highScale).CopyTo(data, highOffset);
                lowOffset += stride;
                highOffset += stride;
                oddAlpha = nextOddAlpha;
                evenBeta = nextEvenBeta;
                previousOddGamma = oddGamma;
            }

            var oddHeight = low > high;
            var finalEvenBeta = oddHeight ? bands[high] + (oddAlpha + oddAlpha) * beta : evenBeta;
            var finalOddGamma = oddAlpha + (evenBeta + finalEvenBeta) * gamma;
            var finalEvenDelta = evenBeta + ((high == 1 ? finalOddGamma : previousOddGamma) + finalOddGamma) * delta;
            (finalEvenDelta * lowScale).CopyTo(data, lowOffset);
            (finalOddGamma * highScale).CopyTo(data, highOffset);
            if (oddHeight)
            {
                ((finalEvenBeta + (finalOddGamma + finalOddGamma) * delta) * lowScale).CopyTo(data, lowOffset + stride);
            }
        }

        private static void WriteInverseColumnStripe(float[] data, int offset, int stride, Vector<float>[] bands, int low, int high)
        {
            var delta = new Vector<float>(-Delta97InverseSingle);
            var gamma = new Vector<float>(-Gamma97InverseSingle);
            var beta = new Vector<float>(-Beta97InverseSingle);
            var alpha = new Vector<float>(-Alpha97InverseSingle);
            var odd = bands[low];
            var even = bands[0] + (odd + odd) * delta;
            var previousLiftedEven = Vector<float>.Zero;
            var previousLiftedOdd = Vector<float>.Zero;
            // Each lift reads its closest neighbors. Carry the values needed by
            // the next row and emit a reconstructed odd row one step later.
            for (var y = 0; y < high; y++)
            {
                var nextOdd = y + 1 < high ? bands[low + y + 1] : odd;
                var nextEven = y + 1 < low ? bands[y + 1] + (odd + nextOdd) * delta : even;
                var liftedOdd = odd + (even + nextEven) * gamma;
                var liftedEven = even + ((y == 0 ? liftedOdd : previousLiftedOdd) + liftedOdd) * beta;
                liftedEven.CopyTo(data, offset);
                if (y != 0)
                {
                    (previousLiftedOdd + (previousLiftedEven + liftedEven) * alpha).CopyTo(data, offset - stride);
                }

                offset += 2 * stride;
                previousLiftedEven = liftedEven;
                previousLiftedOdd = liftedOdd;
                even = nextEven;
                odd = nextOdd;
            }

            var lastEven = previousLiftedEven;
            if (low > high)
            {
                lastEven = even + (previousLiftedOdd + previousLiftedOdd) * beta;
                lastEven.CopyTo(data, offset);
            }

            (previousLiftedOdd + (previousLiftedEven + lastEven) * alpha).CopyTo(data, offset - stride);
        }

        private static void LiftColumnBand(Vector<float>[] bands, int dst, int count, int src, int neighbors, bool high, float coefficient)
        {
            var factor = new Vector<float>(coefficient);
            var i = 0;
            if (!high)
            {
                bands[dst] += (bands[src] + bands[src]) * factor;
                i++;
            }

            var left = high ? src : src - 1;
            var end = high ? neighbors - 1 : neighbors;
            for (; i < end; i++)
            {
                bands[dst + i] += (bands[left + i] + bands[left + i + 1]) * factor;
            }

            if (i < count)
            {
                var last = bands[src + neighbors - 1];
                bands[dst + i] += (last + last) * factor;
            }
        }
    }
}

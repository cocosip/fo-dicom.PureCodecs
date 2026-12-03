using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal static class JpegColorConverter
    {
        private const int RgbYScale = 19595;
        private const int GbgYScale = 38470;
        private const int BgbYScale = 7471;
        private const int RgbCbScale = 11059;
        private const int GbgCbScale = 21709;
        private const int BgbCbScale = 32768;
        private const int RgbCrScale = 32768;
        private const int GbgCrScale = 27439;
        private const int BgbCrScale = 5329;
        private const int ColorScaleBits = 16;
        private const int ColorHalf = 1 << (ColorScaleBits - 1);
        private static readonly long[] RedGreenDifferences = CreateRgbDifferences(red: true);
        private static readonly long[] BlueGreenDifferences = CreateRgbDifferences(red: false);
        private static readonly byte[] RedSamples = CreateColorSamples(1.402);
        private static readonly byte[] BlueSamples = CreateColorSamples(1.772);
        private static readonly byte[] GreenSamples;
        private static readonly ushort[] GreenOffsets;

        static JpegColorConverter()
        {
            // Most chroma pairs index the same saturation ramp at different starting offsets.
            var samples = new System.Collections.Generic.List<byte>(1280);
            for (var value = -256; value < 512; value++)
            {
                samples.Add((byte)Math.Max(0, Math.Min(255, value)));
            }

            GreenOffsets = new ushort[256 * 256];
            for (var cb = 0; cb < 256; cb++)
            {
                for (var cr = 0; cr < 256; cr++)
                {
                    var delta = -0.344136 * (cb - 128) - 0.714136 * (cr - 128);
                    var offset = 256 + (int)Math.Floor(delta + 0.5);
                    if (Math.Abs(delta + 0.5 - Math.Round(delta + 0.5)) < 1e-10)
                    {
                        // Evaluate half-integer boundaries in the original floating-point operation order.
                        offset = samples.Count;
                        for (var y = 0; y < 256; y++)
                        {
                            samples.Add(Clamp(y - 0.344136 * (cb - 128) - 0.714136 * (cr - 128)));
                        }
                    }

                    GreenOffsets[(cb << 8) | cr] = (ushort)offset;
                }
            }

            GreenSamples = samples.ToArray();
        }

        public static byte[] RgbToYbrFull(byte[] rgb)
        {
            if (rgb == null)
            {
                throw new ArgumentNullException(nameof(rgb));
            }

            if (rgb.Length % 3 != 0)
            {
                throw JpegMarkerReader.CreateException("JPEG RGB frame length must be divisible by 3.");
            }

            var ybr = new byte[rgb.Length];
            ref var input = ref MemoryMarshal.GetReference(rgb.AsSpan());
            ref var output = ref MemoryMarshal.GetReference(ybr.AsSpan());
            ref var redTable = ref RedGreenDifferences[255];
            ref var blueTable = ref BlueGreenDifferences[255];
            for (var index = 0; index < rgb.Length; index += 3)
            {
                var red = Unsafe.Add(ref input, index);
                var green = Unsafe.Add(ref input, index + 1);
                var blue = Unsafe.Add(ref input, index + 2);
                var sums = Unsafe.Add(ref redTable, red - green) + Unsafe.Add(ref blueTable, blue - green);
                Unsafe.Add(ref output, index) = unchecked((byte)(green + (sums >> ColorScaleBits)));
                Unsafe.Add(ref output, index + 1) = unchecked((byte)(sums >> 32));
                Unsafe.Add(ref output, index + 2) = unchecked((byte)(sums >> 41));
            }

            return ybr;
        }

        private static long[] CreateRgbDifferences(bool red)
        {
            var table = new long[511];
            for (var delta = -255; delta <= 255; delta++)
            {
                // Y is green plus a 16-bit fixed-point correction. Its bias of 256 vanishes in the output byte.
                var y = red ? RgbYScale * delta + (256 << ColorScaleBits) + ColorHalf : BgbYScale * delta;
                // Blue contributes exactly half of B-G to Cb, and red exactly half of R-G to Cr.
                // Round the other contribution to half units first, preserving the original half-step tie rule.
                var cb = red ? 256 + ((-RgbCbScale * delta + ColorHalf - 1) >> 15) : delta;
                var cr = red ? delta : 256 + ((-BgbCrScale * delta + ColorHalf - 1) >> 15);
                // Combined chroma entries fit in nine bits each even when a single contribution is negative.
                table[delta + 255] = y + ((long)cb << 31) + ((long)cr << 40);
            }

            return table;
        }

        public static byte[] YbrFullToRgb(byte[] ybr)
        {
            if (ybr == null)
            {
                throw new ArgumentNullException(nameof(ybr));
            }

            if (ybr.Length % 3 != 0)
            {
                throw JpegMarkerReader.CreateException("JPEG YBR_FULL frame length must be divisible by 3.");
            }

            var rgb = new byte[ybr.Length];
            for (var index = 0; index < ybr.Length; index += 3)
            {
                WriteRgb(ybr[index], ybr[index + 1], ybr[index + 2], rgb, index);
            }

            return rgb;
        }

        public static ushort[] RgbToYbrFull(ushort[] rgb, int samplePrecision)
        {
            ValidateHighPrecisionColorFrame(rgb, samplePrecision, "RGB");
            var center = 1 << (samplePrecision - 1);
            var ybr = new ushort[rgb.Length];
            for (var index = 0; index < rgb.Length; index += 3)
            {
                var red = rgb[index];
                var green = rgb[index + 1];
                var blue = rgb[index + 2];
                ybr[index] = (ushort)((RgbYScale * red + GbgYScale * green + BgbYScale * blue + ColorHalf) >> ColorScaleBits);
                ybr[index + 1] = ClampHighPrecision(
                    (-RgbCbScale * red - GbgCbScale * green + BgbCbScale * blue + (center << ColorScaleBits) + ColorHalf - 1) >> ColorScaleBits,
                    samplePrecision);
                ybr[index + 2] = ClampHighPrecision(
                    (RgbCrScale * red - GbgCrScale * green - BgbCrScale * blue + (center << ColorScaleBits) + ColorHalf - 1) >> ColorScaleBits,
                    samplePrecision);
            }

            return ybr;
        }

        public static ushort[] YbrFullToRgb(ushort[] ybr, int samplePrecision)
        {
            ValidateHighPrecisionColorFrame(ybr, samplePrecision, "YBR_FULL");
            var center = 1 << (samplePrecision - 1);
            var rgb = new ushort[ybr.Length];
            for (var index = 0; index < ybr.Length; index += 3)
            {
                var y = ybr[index];
                var cb = ybr[index + 1] - center;
                var cr = ybr[index + 2] - center;
                rgb[index] = ClampHighPrecision(y + 1.402 * cr, samplePrecision);
                rgb[index + 1] = ClampHighPrecision(y - 0.344136 * cb - 0.714136 * cr, samplePrecision);
                rgb[index + 2] = ClampHighPrecision(y + 1.772 * cb, samplePrecision);
            }

            return rgb;
        }

        public static byte[] YbrFull422ToRgb(byte[] ybr)
        {
            if (ybr == null)
            {
                throw new ArgumentNullException(nameof(ybr));
            }

            if (ybr.Length % 4 != 0)
            {
                throw JpegMarkerReader.CreateException("JPEG YBR_FULL_422 frame length must be divisible by 4.");
            }

            var rgb = new byte[(ybr.Length / 4) * 6];
            var output = 0;
            for (var index = 0; index < ybr.Length; index += 4)
            {
                var y1 = ybr[index];
                var y2 = ybr[index + 1];
                var cb = ybr[index + 2];
                var cr = ybr[index + 3];
                WriteRgb(y1, cb, cr, rgb, output);
                WriteRgb(y2, cb, cr, rgb, output + 3);
                output += 6;
            }

            return rgb;
        }

        public static byte[] PlanarRgbToInterleaved(byte[] planar, int pixelCount)
        {
            if (planar == null)
            {
                throw new ArgumentNullException(nameof(planar));
            }

            if (pixelCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pixelCount));
            }

            if (planar.Length != pixelCount * 3)
            {
                throw JpegMarkerReader.CreateException("JPEG planar RGB frame length does not match pixel count.");
            }

            var interleaved = new byte[planar.Length];
            for (var pixel = 0; pixel < pixelCount; pixel++)
            {
                interleaved[pixel * 3] = planar[pixel];
                interleaved[pixel * 3 + 1] = planar[pixelCount + pixel];
                interleaved[pixel * 3 + 2] = planar[pixelCount * 2 + pixel];
            }

            return interleaved;
        }

        public static byte[] InterleavedRgbToPlanar(byte[] interleaved, int pixelCount)
        {
            if (interleaved == null)
            {
                throw new ArgumentNullException(nameof(interleaved));
            }

            if (interleaved.Length != pixelCount * 3)
            {
                throw JpegMarkerReader.CreateException("JPEG interleaved RGB frame length does not match pixel count.");
            }

            var planar = new byte[interleaved.Length];
            for (var pixel = 0; pixel < pixelCount; pixel++)
            {
                planar[pixel] = interleaved[pixel * 3];
                planar[pixelCount + pixel] = interleaved[pixel * 3 + 1];
                planar[pixelCount * 2 + pixel] = interleaved[pixel * 3 + 2];
            }

            return planar;
        }

        public static ushort[] PlanarToInterleaved(ushort[] planar, int pixelCount)
        {
            if (planar == null)
            {
                throw new ArgumentNullException(nameof(planar));
            }

            if (planar.Length != pixelCount * 3)
            {
                throw JpegMarkerReader.CreateException("JPEG planar frame length does not match pixel count.");
            }

            var interleaved = new ushort[planar.Length];
            for (var pixel = 0; pixel < pixelCount; pixel++)
            {
                interleaved[pixel * 3] = planar[pixel];
                interleaved[pixel * 3 + 1] = planar[pixelCount + pixel];
                interleaved[pixel * 3 + 2] = planar[pixelCount * 2 + pixel];
            }

            return interleaved;
        }

        public static ushort[] InterleavedToPlanar(ushort[] interleaved, int pixelCount)
        {
            if (interleaved == null)
            {
                throw new ArgumentNullException(nameof(interleaved));
            }

            if (interleaved.Length != pixelCount * 3)
            {
                throw JpegMarkerReader.CreateException("JPEG interleaved frame length does not match pixel count.");
            }

            var planar = new ushort[interleaved.Length];
            for (var pixel = 0; pixel < pixelCount; pixel++)
            {
                planar[pixel] = interleaved[pixel * 3];
                planar[pixelCount + pixel] = interleaved[pixel * 3 + 1];
                planar[pixelCount * 2 + pixel] = interleaved[pixel * 3 + 2];
            }

            return planar;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void WriteRgb(byte y, byte cb, byte cr, byte[] rgb, int offset) =>
            WriteRgb(y, (cb << 8) | cr, rgb, offset);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void WriteRgb(int y, int chroma, byte[] rgb, int offset)
        {
            var pixel = PackRgb(y, chroma);
            rgb[offset] = (byte)pixel;
            rgb[offset + 1] = (byte)(pixel >> 8);
            rgb[offset + 2] = (byte)(pixel >> 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint PackRgb(int y, int chroma)
        {
            var row = y << 8;
            var red = RedSamples[row | (chroma & 255)];
            var green = GreenSamples[y + GreenOffsets[chroma]];
            var blue = BlueSamples[row | (chroma >> 8)];
            return (uint)(red | (green << 8) | (blue << 16));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ulong PackRgbPair(int firstY, int firstChroma, int secondY, int secondChroma) =>
            PackRgb(firstY, firstChroma) | ((ulong)PackRgb(secondY, secondChroma) << 24);

        private static byte[] CreateColorSamples(double scale)
        {
            var samples = new byte[256 * 256];
            for (var y = 0; y < 256; y++)
            {
                for (var chroma = 0; chroma < 256; chroma++)
                {
                    samples[(y << 8) | chroma] = Clamp(y + scale * (chroma - 128));
                }
            }

            return samples;
        }

        private static byte Clamp(double value)
        {
            var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            if (rounded < 0)
            {
                return 0;
            }

            if (rounded > 255)
            {
                return 255;
            }

            return (byte)rounded;
        }

        private static void ValidateHighPrecisionColorFrame(ushort[] frame, int samplePrecision, string colorSpace)
        {
            if (frame == null)
            {
                throw new ArgumentNullException(nameof(frame));
            }

            if (samplePrecision < 2 || samplePrecision > 16)
            {
                throw new ArgumentOutOfRangeException(nameof(samplePrecision));
            }

            if (frame.Length % 3 != 0)
            {
                throw JpegMarkerReader.CreateException($"JPEG {colorSpace} frame length must be divisible by 3.");
            }
        }

        private static ushort ClampHighPrecision(double value, int samplePrecision)
        {
            var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            return ClampHighPrecision(rounded, samplePrecision);
        }

        private static ushort ClampHighPrecision(int value, int samplePrecision)
        {
            var maximum = (1 << samplePrecision) - 1;
            if (value < 0)
            {
                return 0;
            }

            if (value > maximum)
            {
                return (ushort)maximum;
            }

            return (ushort)value;
        }
    }
}

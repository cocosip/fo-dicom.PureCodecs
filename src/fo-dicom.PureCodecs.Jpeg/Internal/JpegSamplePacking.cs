using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal static class JpegSamplePacking
    {
        internal static int[] WidenSamples(byte[] samples)
        {
            var output = new int[samples.Length];
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var lanes = Vector<int>.Count;
                for (; index <= samples.Length - Vector<byte>.Count; index += Vector<byte>.Count)
                {
                    Vector.Widen(new Vector<byte>(samples, index), out var low, out var high);
                    Vector.Widen(low, out var first, out var second);
                    Vector.Widen(high, out var third, out var fourth);
                    Vector.AsVectorInt32(first).CopyTo(output, index);
                    Vector.AsVectorInt32(second).CopyTo(output, index + lanes);
                    Vector.AsVectorInt32(third).CopyTo(output, index + 2 * lanes);
                    Vector.AsVectorInt32(fourth).CopyTo(output, index + 3 * lanes);
                }
            }

            for (; index < samples.Length; index++)
            {
                output[index] = samples[index];
            }

            return output;
        }

        internal static int[] WidenSamples(ushort[] samples)
        {
            var output = new int[samples.Length];
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var lanes = Vector<int>.Count;
                for (; index <= samples.Length - Vector<ushort>.Count; index += Vector<ushort>.Count)
                {
                    Vector.Widen(new Vector<ushort>(samples, index), out var low, out var high);
                    Vector.AsVectorInt32(low).CopyTo(output, index);
                    Vector.AsVectorInt32(high).CopyTo(output, index + lanes);
                }
            }

            for (; index < samples.Length; index++)
            {
                output[index] = samples[index];
            }

            return output;
        }

        internal static ushort[] PackWide(int[] samples, int sampleCount)
        {
            var output = new ushort[sampleCount];
            PackWide(samples, sampleCount, output, 0);
            return output;
        }

        internal static void PackWide(int[] samples, int sampleCount, ushort[] output, int offset)
        {
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var lanes = Vector<int>.Count;
                for (; index <= sampleCount - Vector<ushort>.Count; index += Vector<ushort>.Count)
                {
                    Vector.Narrow(Vector.AsVectorUInt32(new Vector<int>(samples, index)),
                        Vector.AsVectorUInt32(new Vector<int>(samples, index + lanes))).CopyTo(output, offset + index);
                }
            }

            for (; index < sampleCount; index++)
            {
                output[offset + index] = (ushort)samples[index];
            }
        }

        internal static void PackLittleEndianWords(int[] samples, int count, byte[] output, int pixelOffset)
        {
            var bytes = output.AsSpan(pixelOffset * 2, checked(count * 2));
            var index = 0;
            if (BitConverter.IsLittleEndian && Vector.IsHardwareAccelerated)
            {
                ref var first = ref MemoryMarshal.GetReference(bytes);
                for (; index <= count - Vector<ushort>.Count; index += Vector<ushort>.Count)
                {
                    var packed = Vector.Narrow(Vector.AsVectorUInt32(new Vector<int>(samples, index)),
                        Vector.AsVectorUInt32(new Vector<int>(samples, index + Vector<int>.Count)));
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref first, index * 2), packed);
                }
            }

            for (; index < count; index++)
            {
                bytes[index * 2] = (byte)samples[index];
                bytes[index * 2 + 1] = (byte)(samples[index] >> 8);
            }
        }

        internal static byte[] PackEightBit(int[] samples, int sampleCount)
        {
            var output = new byte[sampleCount];
            PackEightBit(samples, sampleCount, output, 0);
            return output;
        }

        internal static void PackEightBit(int[] samples, int sampleCount, byte[] bytes, int offset)
        {
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var lanes = Vector<int>.Count;
                for (; index <= sampleCount - Vector<byte>.Count; index += Vector<byte>.Count)
                {
                    var first = Vector.Narrow(Vector.AsVectorUInt32(new Vector<int>(samples, index)),
                        Vector.AsVectorUInt32(new Vector<int>(samples, index + lanes)));
                    var second = Vector.Narrow(Vector.AsVectorUInt32(new Vector<int>(samples, index + 2 * lanes)),
                        Vector.AsVectorUInt32(new Vector<int>(samples, index + 3 * lanes)));
                    Vector.Narrow(first, second).CopyTo(bytes, offset + index);
                }
            }

            for (; index < sampleCount; index++)
            {
                bytes[offset + index] = (byte)samples[index];
            }
        }
    }
}

using System;
using System.Buffers;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.Rle.Internal
{
    internal static class RleSegmentCodec
    {
        private const int MaximumRunLength = 128;

        public static byte[] Decode(byte[] encoded, int expectedLength)
        {
            if (encoded == null)
            {
                throw new ArgumentNullException(nameof(encoded));
            }

            if (expectedLength < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(expectedLength));
            }

            var output = new byte[expectedLength];
            Decode(encoded, 0, encoded.Length, output, 0, 1, expectedLength, allowPadding: false);
            return output;
        }

        public static void Decode(byte[] encoded, int inputIndex, int inputEnd, byte[] output,
            int destinationIndex, int stride, int expectedLength, bool allowPadding)
        {
            var outputIndex = 0;

            while (inputIndex < inputEnd)
            {
                var control = unchecked((sbyte)encoded[inputIndex++]);
                if (control >= 0)
                {
                    var literalLength = control + 1;
                    if (literalLength > inputEnd - inputIndex)
                    {
                        if (allowPadding && control == 0 && inputIndex == inputEnd && outputIndex == expectedLength)
                        {
                            break;
                        }

                        throw CreateException("RLE Lossless literal run exceeds segment input.");
                    }

                    if (literalLength > expectedLength - outputIndex)
                    {
                        throw CreateException("RLE Lossless literal run exceeds segment output.");
                    }

                    if (stride == 1)
                    {
                        Buffer.BlockCopy(encoded, inputIndex, output, destinationIndex, literalLength);
                        inputIndex += literalLength;
                        destinationIndex += literalLength;
                    }
                    else
                    {
                        var literalEnd = inputIndex + literalLength;
                        while (literalEnd - inputIndex >= 4)
                        {
                            output[destinationIndex] = encoded[inputIndex];
                            output[destinationIndex + stride] = encoded[inputIndex + 1];
                            output[destinationIndex + 2 * stride] = encoded[inputIndex + 2];
                            output[destinationIndex + 3 * stride] = encoded[inputIndex + 3];
                            inputIndex += 4;
                            destinationIndex += 4 * stride;
                        }

                        while (inputIndex < literalEnd)
                        {
                            output[destinationIndex] = encoded[inputIndex++];
                            destinationIndex += stride;
                        }
                    }

                    outputIndex += literalLength;
                    continue;
                }

                if (control == -128)
                {
                    continue;
                }

                var repeatLength = 1 - control;
                if (inputIndex == inputEnd)
                {
                    throw CreateException("RLE Lossless repeat run is missing its repeated byte.");
                }

                if (repeatLength > expectedLength - outputIndex)
                {
                    throw CreateException("RLE Lossless repeat run exceeds segment output.");
                }

                var repeated = encoded[inputIndex++];
                if (stride == 1)
                {
                    output.AsSpan(destinationIndex, repeatLength).Fill(repeated);
                    destinationIndex += repeatLength;
                }
                else
                {
                    var remaining = repeatLength;
                    for (; remaining >= 4; remaining -= 4)
                    {
                        output[destinationIndex] = repeated;
                        output[destinationIndex + stride] = repeated;
                        output[destinationIndex + 2 * stride] = repeated;
                        output[destinationIndex + 3 * stride] = repeated;
                        destinationIndex += 4 * stride;
                    }

                    for (; remaining > 0; remaining--)
                    {
                        output[destinationIndex] = repeated;
                        destinationIndex += stride;
                    }
                }

                outputIndex += repeatLength;
            }

            if (outputIndex != expectedLength)
            {
                throw CreateException($"RLE Lossless decoded segment length {outputIndex} does not match expected length {expectedLength}.");
            }
        }

        public static byte[] Encode(byte[] source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            var encoded = ArrayPool<byte>.Shared.Rent(GetMaximumEncodedLength(source.Length));
            try
            {
                var encodedLength = Encode(source, encoded);
                var result = new byte[encodedLength];
                Buffer.BlockCopy(encoded, 0, result, 0, encodedLength);
                return result;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(encoded);
            }
        }

        public static int Encode(byte[] source, byte[] destination)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (destination.Length < GetMaximumEncodedLength(source.Length))
            {
                throw new ArgumentException("RLE Lossless destination buffer is shorter than the maximum encoded length.", nameof(destination));
            }

            return Encode(source, 0, 1, source.Length, destination, 0, stackalloc byte[132]);
        }

        public static int Encode(byte[] source, int sourceIndex, int stride, int sourceLength,
            Span<byte> destination, int destinationIndex, Span<byte> literalBuffer)
        {
            var literalLength = 0;
            var previous = -1;
            var repeatLength = 0;
            var outputIndex = destinationIndex;

            for (var index = 0; index < sourceLength; index++, sourceIndex += stride)
            {
                var value = source[sourceIndex];
                if (value == previous)
                {
                    repeatLength++;
                    if (repeatLength > 2 && literalLength > 0)
                    {
                        FlushLiterals(destination, ref outputIndex, literalBuffer, ref literalLength);
                    }
                    else if (repeatLength > MaximumRunLength)
                    {
                        WriteRepeatRuns(destination, ref outputIndex, (byte)previous, MaximumRunLength);
                        repeatLength -= MaximumRunLength;
                    }

                    continue;
                }

                switch (repeatLength)
                {
                    case 0:
                        break;
                    case 1:
                        literalBuffer[literalLength++] = (byte)previous;
                        break;
                    case 2:
                        literalBuffer[literalLength++] = (byte)previous;
                        literalBuffer[literalLength++] = (byte)previous;
                        break;
                    default:
                        WriteRepeatRuns(destination, ref outputIndex, (byte)previous, repeatLength);
                        break;
                }

                FlushOversizedLiterals(destination, ref outputIndex, literalBuffer, ref literalLength);
                previous = value;
                repeatLength = 1;
            }

            if (repeatLength < 2)
            {
                while (repeatLength > 0)
                {
                    literalBuffer[literalLength++] = (byte)previous;
                    repeatLength--;
                }
            }

            FlushLiterals(destination, ref outputIndex, literalBuffer, ref literalLength);
            if (repeatLength >= 2)
            {
                WriteRepeatRuns(destination, ref outputIndex, (byte)previous, repeatLength);
            }

            return outputIndex - destinationIndex;
        }

        public static int GetMaximumEncodedLength(int sourceLength)
        {
            var literalRunCount = sourceLength / MaximumRunLength;
            if (sourceLength % MaximumRunLength != 0)
            {
                literalRunCount++;
            }

            return checked(sourceLength + literalRunCount);
        }

        private static void FlushOversizedLiterals(Span<byte> destination, ref int outputIndex, Span<byte> literalBuffer, ref int literalLength)
        {
            while (literalLength > MaximumRunLength)
            {
                WriteLiteral(destination, ref outputIndex, literalBuffer, MaximumRunLength);
                literalBuffer.Slice(MaximumRunLength, literalLength - MaximumRunLength).CopyTo(literalBuffer);
                literalLength -= MaximumRunLength;
            }
        }

        private static void WriteRepeatRuns(Span<byte> destination, ref int outputIndex, byte value, int count)
        {
            while (count > 0)
            {
                var runLength = Math.Min(MaximumRunLength, count);
                destination[outputIndex++] = unchecked((byte)(1 - runLength));
                destination[outputIndex++] = value;
                count -= runLength;
            }
        }

        private static void FlushLiterals(Span<byte> destination, ref int outputIndex, Span<byte> literalBuffer, ref int literalLength)
        {
            while (literalLength > 0)
            {
                var count = Math.Min(MaximumRunLength, literalLength);
                WriteLiteral(destination, ref outputIndex, literalBuffer, count);
                literalBuffer.Slice(count, literalLength - count).CopyTo(literalBuffer);
                literalLength -= count;
            }
        }

        private static void WriteLiteral(Span<byte> destination, ref int outputIndex, Span<byte> literalBuffer, int count)
        {
            destination[outputIndex++] = (byte)(count - 1);
            literalBuffer.Slice(0, count).CopyTo(destination.Slice(outputIndex));
            outputIndex += count;
        }

        private static DicomCodecException CreateException(string message)
        {
            return new DicomCodecException(message);
        }
    }
}

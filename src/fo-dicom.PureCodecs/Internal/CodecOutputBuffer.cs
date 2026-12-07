using System;
using FellowOakDicom.IO.Buffer;

namespace FellowOakDicom.PureCodecs.Internal
{
    internal static class CodecOutputBuffer
    {
        private const long MemoryBufferThreshold = 1024 * 1024;

        public static IByteBuffer CreateEvenLength(byte[] data, int frameCount)
        {
            if ((data.Length & 1) != 0)
            {
                Array.Resize(ref data, data.Length + 1);
            }

            return Create(data, frameCount);
        }

        public static IByteBuffer Create(byte[] data, int frameCount)
        {
            return data.LongLength >= MemoryBufferThreshold || frameCount > 1
                ? (IByteBuffer)new TempFileBuffer(data)
                : new MemoryByteBuffer(data);
        }
    }
}

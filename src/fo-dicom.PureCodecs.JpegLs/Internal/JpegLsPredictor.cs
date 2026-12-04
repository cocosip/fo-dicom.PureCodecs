using System.Runtime.CompilerServices;
using System;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal static class JpegLsPredictor
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Predict(int left, int above, int aboveLeft)
        {
            return Math.Min(Math.Max(left + above - aboveLeft, Math.Min(left, above)), Math.Max(left, above));
        }
    }
}

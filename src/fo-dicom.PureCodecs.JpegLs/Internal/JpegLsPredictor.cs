using System.Runtime.CompilerServices;
using System;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal static class JpegLsPredictor
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Predict(int left, int above, int aboveLeft)
        {
            if (aboveLeft >= Math.Max(left, above))
            {
                return Math.Min(left, above);
            }

            if (aboveLeft <= Math.Min(left, above))
            {
                return Math.Max(left, above);
            }

            return left + above - aboveLeft;
        }
    }
}

using System.Runtime.CompilerServices;
using System;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal static class JpegLsPredictor
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Predict(int left, int above, int aboveLeft)
        {
            if (aboveLeft == above) { return left; }
            if (aboveLeft == left) { return above; }
            var difference = left - above;
            var negative = difference & (difference >> 31);
            var minimum = above + negative;
            var maximum = left - negative;
            var prediction = left + above - aboveLeft;
            var lower = prediction - minimum;
            prediction -= lower & (lower >> 31);
            var upper = maximum - prediction;
            return prediction + (upper & (upper >> 31));
        }
    }
}

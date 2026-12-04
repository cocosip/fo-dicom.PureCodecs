using System.Runtime.CompilerServices;
using System;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal struct JpegLsRegularContextState
    {
        private int _parameter;
        internal JpegLsRegularContextState(int initialA, bool isRunContext = false)
        {
            A = initialA;
            B = 0;
            C = 0;
            N = 1;
            IsRunContext = isRunContext;
            _parameter = ComputeGolombParameter(initialA, 1);
        }

        public bool IsRunContext { get; }

        public int A { get; private set; }

        public int B { get; private set; }

        public int C { get; private set; }

        public int N { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetGolombParameter()
        {
            var parameter = _parameter;
            if ((N << parameter) < A || (parameter != 0 && (N << (parameter - 1)) >= A))
            {
                _parameter = parameter = ComputeGolombParameter(A, N);
            }
            return parameter;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int ComputeGolombParameter(int a, int n)
        {
            if (a <= n) { return 0; }
            // Positive integer values are exact doubles. The exponent difference, including
            // the mantissa borrow, gives floor(log2(a / n)) without an integer division.
            var parameter = (int)((BitConverter.DoubleToInt64Bits(a) - BitConverter.DoubleToInt64Bits(n)) >> 52);
            return parameter >= 16 ? 16 : parameter + ((n << parameter) < a ? 1 : 0);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetErrorCorrection(int parameter, int nearLossless)
        {
            if (parameter != 0 || nearLossless != 0)
            {
                return 0;
            }

            return 2 * B + N - 1 < 0 ? -1 : 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(int errorValue, int nearLossless)
        {
            Update(errorValue, nearLossless, resetThreshold: 64);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(int errorValue, int nearLossless, int resetThreshold)
        {
            var errorSign = errorValue >> 31;
            var magnitude = (errorValue ^ errorSign) - errorSign;
            if (magnitude < 0) { throw new OverflowException(); }
            var a = A + magnitude;
            var b = B + errorValue * (2 * nearLossless + 1);
            var c = C;
            var n = N;
            if (n == resetThreshold)
            {
                a >>= 1;
                b >>= 1;
                n >>= 1;
            }
            n++;
            if (b + n <= 0)
            {
                b = Math.Max(b + n, 1 - n);
                c -= c > -128 ? 1 : 0;
            }
            else if (b > 0)
            {
                b = Math.Min(b - n, 0);
                c += c < 127 ? 1 : 0;
            }
            A = a;
            B = b;
            C = c;
            N = n;
        }
    }
}

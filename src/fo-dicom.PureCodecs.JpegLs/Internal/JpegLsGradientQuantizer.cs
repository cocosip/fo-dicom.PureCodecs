using System;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsGradientQuantizer
    {
        private static JpegLsGradientQuantizer? _cached;
        private readonly JpegLsTraits _traits;
        private readonly sbyte[] _gradients;
        private readonly int _offset;
        private readonly bool _saturatedTails;
        private readonly bool _fullRange;

        internal sbyte[] Table => _gradients;

        public static JpegLsGradientQuantizer Create(JpegLsTraits traits)
        {
            var cached = System.Threading.Volatile.Read(ref _cached);
            if (cached != null && cached._traits.MaximumSampleValue == traits.MaximumSampleValue
                && cached._traits.NearLossless == traits.NearLossless
                && cached._traits.Threshold1 == traits.Threshold1
                && cached._traits.Threshold2 == traits.Threshold2
                && cached._traits.Threshold3 == traits.Threshold3)
            {
                return cached;
            }
            var quantizer = new JpegLsGradientQuantizer(traits);
            System.Threading.Volatile.Write(ref _cached, quantizer);
            return quantizer;
        }

        public JpegLsGradientQuantizer(JpegLsTraits traits)
        {
            _traits = traits;
            // Saturated tails need no table; cap unusual custom thresholds as well.
            _fullRange = traits.MaximumSampleValue <= 4095;
            _offset = _fullRange ? traits.MaximumSampleValue : System.Math.Min(traits.Threshold3, 4095);
            _saturatedTails = _offset >= traits.Threshold3;
            _gradients = new sbyte[2 * _offset + 1];
            for (var index = 0; index < _gradients.Length; index++)
            {
                _gradients[index] = (sbyte)Quantize(index - _offset);
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public void ComputeContext(int left, int above, int aboveLeft, int aboveRight, out int q1, out int q2, out int q3)
        {
            q1 = Lookup(aboveRight - above);
            q2 = Lookup(above - aboveLeft);
            q3 = Lookup(aboveLeft - left);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal int LookupReconstructed(int gradient)
        {
            // Reconstructed samples are clipped to MAXVAL, so this index is in the full-range table.
            return _fullRange
                ? System.Runtime.CompilerServices.Unsafe.Add(ref System.Runtime.InteropServices.MemoryMarshal.GetReference(_gradients.AsSpan()), gradient + _offset)
                : Lookup(gradient);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal int Lookup(int gradient)
        {
            var index = gradient + _offset;
            if ((uint)index < (uint)_gradients.Length) { return _gradients[index]; }
            if (_fullRange) { throw new System.IndexOutOfRangeException(); }
            return _saturatedTails ? (gradient < 0 ? -4 : 4) : Quantize(gradient);
        }

        private int Quantize(int gradient)
        {
            if (gradient <= -_traits.Threshold3)
            {
                return -4;
            }

            if (gradient <= -_traits.Threshold2)
            {
                return -3;
            }

            if (gradient <= -_traits.Threshold1)
            {
                return -2;
            }

            if (gradient < -_traits.NearLossless)
            {
                return -1;
            }

            if (gradient <= _traits.NearLossless)
            {
                return 0;
            }

            if (gradient < _traits.Threshold1)
            {
                return 1;
            }

            if (gradient < _traits.Threshold2)
            {
                return 2;
            }

            return gradient < _traits.Threshold3 ? 3 : 4;
        }
    }
}

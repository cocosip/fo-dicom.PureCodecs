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
        private short[]? _encodingErrors;
        private readonly JpegLsRegularContextState[] _initialContexts;

        internal ref sbyte ZeroGradient => ref _gradients[_offset];

        internal JpegLsRegularContextState[] CreateContexts() => (JpegLsRegularContextState[])_initialContexts.Clone();

        internal short[] GetEncodingErrors()
        {
            var errors = System.Threading.Volatile.Read(ref _encodingErrors);
            if (errors != null) { return errors; }
            var maximum = _traits.MaximumSampleValue;
            errors = new short[2 * maximum + 1];
            for (var i = 0; i < errors.Length; i++)
            {
                errors[i] = (short)_traits.ComputeErrorValue(i - maximum);
            }
            System.Threading.Volatile.Write(ref _encodingErrors, errors);
            return errors;
        }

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
            var initialA = Math.Max(2, (traits.Range + 32) / 64);
            _initialContexts = new JpegLsRegularContextState[365];
            _initialContexts.AsSpan().Fill(new JpegLsRegularContextState(initialA));
            _initialContexts[0] = new JpegLsRegularContextState(initialA, isRunContext: true);
            // Saturated tails need no table; cap unusual custom thresholds as well.
            _fullRange = traits.MaximumSampleValue <= 4095;
            _offset = _fullRange ? traits.MaximumSampleValue : System.Math.Min(traits.Threshold3, 4095);
            _saturatedTails = _offset >= traits.Threshold3;
            _gradients = new sbyte[2 * _offset + 1];
            var first = 0;
            FillThrough(-traits.Threshold3, -4);
            FillThrough(-traits.Threshold2, -3);
            FillThrough(-traits.Threshold1, -2);
            FillThrough(-traits.NearLossless - 1, -1);
            FillThrough(traits.NearLossless, 0);
            FillThrough(traits.Threshold1 - 1, 1);
            FillThrough(traits.Threshold2 - 1, 2);
            FillThrough(traits.Threshold3 - 1, 3);
            FillThrough(_offset, 4);

            void FillThrough(int gradient, sbyte value)
            {
                var end = Math.Max(0, Math.Min(_gradients.Length, gradient + _offset + 1));
                _gradients.AsSpan(first, end - first).Fill(value);
                first = end;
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

using System.Runtime.CompilerServices;
using System;
using System.Runtime.InteropServices;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsContextModel
    {
        private readonly JpegLsRegularContextState[] _regularContexts;
        private readonly JpegLsGradientQuantizer _quantizer;

        public JpegLsContextModel(int maximumSampleValue, int nearLossless, int resetThreshold)
            : this(JpegLsTraits.CreateDefault(maximumSampleValue, nearLossless, resetThreshold))
        {
        }

        public JpegLsContextModel(JpegLsTraits traits)
        {
            Traits = traits ?? throw new ArgumentNullException(nameof(traits));
            _quantizer = JpegLsGradientQuantizer.Create(Traits);

            var initialA = Math.Max(2, (Traits.Range + 32) / 64);
            _regularContexts = new JpegLsRegularContextState[365];
            _regularContexts.AsSpan().Fill(new JpegLsRegularContextState(initialA));
            _regularContexts[0] = new JpegLsRegularContextState(initialA, isRunContext: true);
        }

        public JpegLsTraits Traits { get; }

        internal sbyte[] GradientTable => _quantizer.Table;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsRunContext(in JpegLsRegularContextState context) => context.IsRunContext;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref JpegLsRegularContextState GetRegularContext(int index)
        {
            if (index < 0 || index >= _regularContexts.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(index), "JPEG-LS regular context index is out of range.");
            }

            return ref _regularContexts[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref JpegLsRegularContextState GetContext(int q1, int q2, int q3, out int sign)
        {
            var contextId = ComputeContextId(q1, q2, q3);
            sign = BitwiseSign(contextId);
            contextId = ApplySign(contextId, sign);
            return ref _regularContexts[contextId];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref JpegLsRegularContextState GetContext(int left, int above, int aboveLeft, int aboveRight, out int sign, out int predicted)
        {
            _quantizer.ComputeContext(left, above, aboveLeft, aboveRight, out var q1, out var q2, out var q3);
            predicted = JpegLsPredictor.Predict(left, above, aboveLeft);
            return ref GetContext(q1, q2, q3, out sign);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int QuantizeGradient(int gradient) => _quantizer.Lookup(gradient);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int QuantizeReconstructedGradient(int gradient) => _quantizer.LookupReconstructed(gradient);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref JpegLsRegularContextState GetReconstructedContext(int index)
        {
            // Three quantized reconstructed gradients give an absolute context ID at most 364.
            return ref Unsafe.Add(ref MemoryMarshal.GetReference(_regularContexts.AsSpan()), index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref JpegLsRegularContextState GetContext(int left, int above, int aboveLeft, int aboveRight,
            ref int horizontalGradient, out int sign, out int predicted)
        {
            var nextGradient = _quantizer.Lookup(aboveRight - above);
            var lastGradient = _quantizer.Lookup(aboveLeft - left);
            predicted = JpegLsPredictor.Predict(left, above, aboveLeft);
            ref var context = ref GetContext(nextGradient, horizontalGradient, lastGradient, out sign);
            horizontalGradient = nextGradient;
            return ref context;
        }

        internal static int ComputeContextId(int q1, int q2, int q3)
        {
            return (q1 * 9 + q2) * 9 + q3;
        }

        internal static int BitwiseSign(int value)
        {
            return value < 0 ? -1 : 0;
        }

        internal static int ApplySign(int value, int sign)
        {
            return (sign ^ value) - sign;
        }
    }
}

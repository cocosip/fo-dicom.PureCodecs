using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsScanEncoder
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _components;
        private readonly JpegLsInterleaveMode _interleave;
        private readonly JpegLsTraits _traits;
        private readonly short[] _encodingErrors;

        internal JpegLsScanEncoder(int width, int height, int components, JpegLsInterleaveMode interleave, JpegLsTraits traits)
        {
            _width = width; _height = height; _components = components; _interleave = interleave; _traits = traits;
            _encodingErrors = traits.NearLossless != 0 && traits.MaximumSampleValue <= 4095
                ? JpegLsGradientQuantizer.Create(traits).GetEncodingErrors()
                : Array.Empty<short>();
        }

        internal byte[] Encode<TSource>(TSource input) where TSource : struct, ISampleSource
        {
            var length = checked((_width + 2) * _components * 2);
            var scratch = ArrayPool<int>.Shared.Rent(length);
            try
            {
                Array.Clear(scratch, 0, length);
                var rows = JpegLsRowState.Create(_width + 2, _components, _interleave, _traits);
                var writer = new JpegLsGolombCodeWriter();
                if (_traits.MaximumSampleValue == 255 && _traits.ResetThreshold == 64)
                {
                    if (_traits.NearLossless == 0) { EncodeRows<LosslessByteMode, TSource>(writer, scratch, rows, input); }
                    else { EncodeRows<NearByteMode, TSource>(writer, scratch, rows, input); }
                }
                else if (_traits.MaximumSampleValue > 4095)
                {
                    if (_traits.NearLossless == 0 && (_traits.MaximumSampleValue & (_traits.MaximumSampleValue + 1)) == 0)
                    {
                        EncodeRows<WideLosslessMode, TSource>(writer, scratch, rows, input);
                    }
                    else { EncodeRows<WideGeneralMode, TSource>(writer, scratch, rows, input); }
                }
                else if (_traits.NearLossless == 0 && (_traits.MaximumSampleValue & (_traits.MaximumSampleValue + 1)) == 0)
                {
                    EncodeRows<LosslessMode, TSource>(writer, scratch, rows, input);
                }
                else { EncodeRows<GeneralMode, TSource>(writer, scratch, rows, input); }
                return writer.ToArray();
            }
            finally { ArrayPool<int>.Shared.Return(scratch); }
        }

        private void EncodeRows<TMode, TSource>(JpegLsGolombCodeWriter writer, int[] scratch, JpegLsRowState[] rows, TSource input)
            where TMode : struct, ICodingMode where TSource : struct, ISampleSource
        {
            if (_interleave == JpegLsInterleaveMode.None || _components == 1)
            {
                for (var component = 0; component < rows.Length; component++)
                {
                    var row = rows[component];
                    for (var y = 0; y < _height; y++)
                    {
                        PrepareRow(scratch, row);
                        EncodeComponentLine<TMode, TSource>(writer, scratch, row, input, y, component);
                        row.Swap();
                    }
                }
                return;
            }
            if (_interleave != JpegLsInterleaveMode.Line && _interleave != JpegLsInterleaveMode.Sample)
            {
                throw new DicomCodecException($"JPEG-LS interleave mode {_interleave} is not supported.");
            }
            for (var y = 0; y < _height; y++)
            {
                foreach (var row in rows) { PrepareRow(scratch, row); }
                if (_interleave == JpegLsInterleaveMode.Sample) { EncodeSampleLine<TMode, TSource>(writer, scratch, rows, input, y); }
                else
                {
                    for (var component = 0; component < rows.Length; component++)
                    {
                        EncodeComponentLine<TMode, TSource>(writer, scratch, rows[component], input, y, component);
                    }
                }
                foreach (var row in rows) { row.Swap(); }
            }
        }

        private void PrepareRow(int[] scratch, JpegLsRowState row)
        {
            scratch[row.Previous] = scratch[row.Current + 1];
            scratch[row.Current] = scratch[row.Previous + 1];
            scratch[row.Previous + _width + 1] = scratch[row.Previous + _width];
        }

        private void EncodeComponentLine<TMode, TSource>(JpegLsGolombCodeWriter writer, int[] scratch, JpegLsRowState row,
            TSource input, int y, int component) where TMode : struct, ICodingMode where TSource : struct, ISampleSource
        {
            ref var origin = ref MemoryMarshal.GetReference(scratch.AsSpan());
            ref var current = ref Unsafe.Add(ref origin, row.Current);
            ref var previous = ref Unsafe.Add(ref origin, row.Previous);
            var model = row.Model;
            ref var gradients = ref model.ZeroGradient;
            ref var contexts = ref model.GetReconstructedContext(0);
            var left = current;
            var horizontal = Quantize<TMode>(model, ref gradients, Unsafe.Add(ref previous, 1) - previous);
            var source = y * _width * _components + component;
            var x = 1;
            while (x <= _width)
            {
                var above = Unsafe.Add(ref previous, x);
                var corner = Unsafe.Add(ref previous, x - 1);
                var next = Quantize<TMode>(model, ref gradients, Unsafe.Add(ref previous, x + 1) - above);
                var id = (next * 9 + horizontal) * 9 + Quantize<TMode>(model, ref gradients, corner - left);
                horizontal = next;
                if (id == 0)
                {
                    var run = CountRun(input, source, _width - x + 1, _components, left, _traits.NearLossless);
                    if (run == 1) { Unsafe.Add(ref current, x) = left; }
                    else if (run > 1) { scratch.AsSpan(row.Current + x, run).Fill(left); }
                    row.Scanner.EncodeRunLength(writer, run, x + run > _width);
                    x += run;
                    source += run * _components;
                    if (x <= _width)
                    {
                        left = EncodeInterruption<TMode>(writer, row.Scanner, input.Read(source), left, Unsafe.Add(ref previous, x), false);
                        Unsafe.Add(ref current, x++) = left;
                        source += _components;
                        row.Scanner.DecrementRunIndex();
                    }
                    if (x <= _width && run != 0) { horizontal = Quantize<TMode>(model, ref gradients, Unsafe.Add(ref previous, x) - Unsafe.Add(ref previous, x - 1)); }
                    continue;
                }
                left = EncodeRegular<TMode>(writer, ref contexts, id, JpegLsPredictor.Predict(left, above, corner), input.Read(source));
                Unsafe.Add(ref current, x++) = left;
                source += _components;
            }
        }

        private void EncodeSampleLine<TMode, TSource>(JpegLsGolombCodeWriter writer, int[] scratch, JpegLsRowState[] rows, TSource input, int y)
            where TMode : struct, ICodingMode where TSource : struct, ISampleSource
        {
            ref var origin = ref MemoryMarshal.GetReference(scratch.AsSpan());
            var model = rows[0].Model;
            ref var gradients = ref model.ZeroGradient;
            ref var contexts = ref model.GetReconstructedContext(0);
            var scanner = rows[0].Scanner;
            var source = y * _width * 3;
            var x = 1;
            while (x <= _width)
            {
                var id0 = ContextAt<TMode>(ref origin, ref gradients, rows[0], x);
                var id1 = ContextAt<TMode>(ref origin, ref gradients, rows[1], x);
                var id2 = ContextAt<TMode>(ref origin, ref gradients, rows[2], x);
                if ((id0 | id1 | id2) == 0)
                {
                    var run = 0;
                    var left0 = Unsafe.Add(ref origin, rows[0].Current + x - 1);
                    var left1 = Unsafe.Add(ref origin, rows[1].Current + x - 1);
                    var left2 = Unsafe.Add(ref origin, rows[2].Current + x - 1);
                    while (x + run <= _width
                        && Math.Abs(input.Read(source + run * 3) - left0) <= _traits.NearLossless
                        && Math.Abs(input.Read(source + run * 3 + 1) - left1) <= _traits.NearLossless
                        && Math.Abs(input.Read(source + run * 3 + 2) - left2) <= _traits.NearLossless) { run++; }
                    scanner.EncodeRunLength(writer, run, x + run > _width);
                    for (var component = 0; component < 3; component++)
                    {
                        var row = rows[component];
                        var left = Unsafe.Add(ref origin, row.Current + x - 1);
                        if (run == 1) { Unsafe.Add(ref origin, row.Current + x) = left; }
                        else if (run > 1) { scratch.AsSpan(row.Current + x, run).Fill(left); }
                        if (x + run <= _width)
                        {
                            Unsafe.Add(ref origin, row.Current + x + run) = EncodeInterruption<TMode>(writer, scanner,
                                input.Read(source + run * 3 + component), left, Unsafe.Add(ref origin, row.Previous + x + run), true);
                        }
                    }
                    x += run;
                    source += run * 3;
                    if (x <= _width) { x++; source += 3; scanner.DecrementRunIndex(); }
                    continue;
                }
                for (var component = 0; component < 3; component++)
                {
                    var row = rows[component];
                    var current = row.Current + x;
                    var previous = row.Previous + x;
                    var id = component == 0 ? id0 : component == 1 ? id1 : id2;
                    var prediction = JpegLsPredictor.Predict(Unsafe.Add(ref origin, current - 1), Unsafe.Add(ref origin, previous), Unsafe.Add(ref origin, previous - 1));
                    Unsafe.Add(ref origin, current) = EncodeRegular<TMode>(writer, ref contexts, id, prediction, input.Read(source + component));
                }
                source += 3;
                x++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ContextAt<TMode>(ref int origin, ref sbyte gradients, JpegLsRowState row, int x)
            where TMode : struct, ICodingMode
        {
            var previous = row.Previous + x;
            var above = Unsafe.Add(ref origin, previous);
            var corner = Unsafe.Add(ref origin, previous - 1);
            var model = row.Model;
            return (Quantize<TMode>(model, ref gradients, Unsafe.Add(ref origin, previous + 1) - above) * 9 + Quantize<TMode>(model, ref gradients, above - corner)) * 9
                + Quantize<TMode>(model, ref gradients, corner - Unsafe.Add(ref origin, row.Current + x - 1));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int EncodeRegular<TMode>(JpegLsGolombCodeWriter writer, ref JpegLsRegularContextState contexts, int id, int prediction, int sample)
            where TMode : struct, ICodingMode
        {
            var sign = id >> 31;
            ref var context = ref Unsafe.Add(ref contexts, (id ^ sign) - sign);
            var maximum = default(TMode).IsByte ? 255 : _traits.MaximumSampleValue;
            prediction += (context.C ^ sign) - sign;
            if ((uint)prediction > (uint)maximum) { prediction = maximum & ~(prediction >> 31); }
            var difference = sample - prediction;
            var error = ComputeError<TMode>((difference ^ sign) - sign);
            var parameter = context.GetGolombParameter();
            var corrected = error ^ context.GetErrorCorrection(parameter, default(TMode).IsLossless ? 0 : _traits.NearLossless);
            if (default(TMode).IsByte && error == 0 && parameter == 0 && context.N < 64)
            {
                // A zero error maps to 0 or 1 depending on the lossless bias correction.
                writer.WriteBits(1, corrected == 0 ? 1 : 2);
                context.AddZeroErrors(1);
                return prediction;
            }
            var mapped = (corrected << 1) ^ (corrected >> 31);
            writer.EncodeMappedValue(parameter, mapped, default(TMode).IsByte ? 32 : _traits.Limit,
                default(TMode).IsByte && default(TMode).IsLossless ? 8 : _traits.QuantizedBitsPerPixel);
            context.Update(error, default(TMode).IsLossless ? 0 : _traits.NearLossless, default(TMode).IsByte ? 64 : _traits.ResetThreshold);
            return default(TMode).IsLossless ? sample & maximum : Reconstruct<TMode>(prediction, (error ^ sign) - sign);
        }

        private int EncodeInterruption<TMode>(JpegLsGolombCodeWriter writer, JpegLsRunModeScanner scanner, int sample, int left, int above, bool sampleInterleaved)
            where TMode : struct, ICodingMode
        {
            var same = !sampleInterleaved && Math.Abs(left - above) <= _traits.NearLossless;
            var prediction = same ? left : above;
            var sign = same || above >= left ? 1 : -1;
            var error = ComputeError<TMode>((sample - prediction) * sign);
            scanner.EncodeRunInterruption(writer, scanner.RunInterruptionContexts[same ? 1 : 0], error);
            return Reconstruct<TMode>(prediction, error * sign);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ComputeError<TMode>(int difference) where TMode : struct, ICodingMode
        {
            if (!default(TMode).IsLossless)
            {
                var index = difference + _traits.MaximumSampleValue;
                return (uint)index < (uint)_encodingErrors.Length
                    ? _encodingErrors[index] : _traits.ComputeErrorValue(difference);
            }
            if (default(TMode).IsByte) { return (sbyte)difference; }
            var maximum = _traits.MaximumSampleValue;
            var half = (maximum + 1) >> 1;
            return ((difference + half) & maximum) - half;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Reconstruct<TMode>(int prediction, int error) where TMode : struct, ICodingMode
        {
            return default(TMode).IsLossless
                ? (prediction + error) & (default(TMode).IsByte ? 255 : _traits.MaximumSampleValue)
                : _traits.ComputeReconstructedSample(prediction, error);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Quantize<TMode>(JpegLsContextModel model, ref sbyte gradients, int difference)
            where TMode : struct, ICodingMode
        {
            return typeof(TMode) == typeof(WideLosslessMode) || typeof(TMode) == typeof(WideGeneralMode)
                ? model.QuantizeReconstructedGradient(difference) : Unsafe.Add(ref gradients, difference);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int CountRun<TSource>(TSource input, int start, int count, int step, int value, int near)
            where TSource : struct, ISampleSource
        {
            if (typeof(TSource) == typeof(ByteSampleSource))
            {
                return Unsafe.As<TSource, ByteSampleSource>(ref input).CountRun(start, count, step, value, near);
            }
            var lower = value - near;
            var range = (uint)(near * 2);
            var run = 0;
            for (var index = start; run < count && (uint)(input.Read(index) - lower) <= range; index += step)
            {
                run++;
            }
            return run;
        }

        private interface ICodingMode { bool IsLossless { get; } bool IsByte { get; } }
        private readonly struct LosslessByteMode : ICodingMode { public bool IsLossless => true; public bool IsByte => true; }
        private readonly struct NearByteMode : ICodingMode { public bool IsLossless => false; public bool IsByte => true; }
        private readonly struct LosslessMode : ICodingMode { public bool IsLossless => true; public bool IsByte => false; }
        private readonly struct GeneralMode : ICodingMode { public bool IsLossless => false; public bool IsByte => false; }
        private readonly struct WideLosslessMode : ICodingMode { public bool IsLossless => true; public bool IsByte => false; }
        private readonly struct WideGeneralMode : ICodingMode { public bool IsLossless => false; public bool IsByte => false; }

        internal interface ISampleSource { int Read(int index); }
        internal readonly struct Int32SampleSource : ISampleSource
        {
            private readonly int[] _samples;
            internal Int32SampleSource(int[] samples) { _samples = samples; }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public int Read(int index) => Unsafe.Add(ref MemoryMarshal.GetReference(_samples.AsSpan()), index);
        }
        internal readonly struct ByteSampleSource : ISampleSource
        {
            private readonly byte[] _samples;
            internal ByteSampleSource(byte[] samples) { _samples = samples; }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public int Read(int index) => Unsafe.Add(ref MemoryMarshal.GetReference(_samples.AsSpan()), index);

            internal int CountRun(int start, int count, int step, int value, int near)
            {
                if (near == 0 && step == 1)
                {
                    ref var first = ref _samples[start];
                    var pattern = (uint)value * 0x01010101u;
                    var length = 0;
                    while (length <= count - 4 && Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref first, length)) == pattern)
                    {
                        length += 4;
                    }
                    while (length < count && Unsafe.Add(ref first, length) == value) { length++; }
                    return length;
                }
                if (Math.Abs(Read(start) - value) > near) { return 0; }
                var run = 1;
                if (step == 1 && Vector.IsHardwareAccelerated && count - run >= Vector<byte>.Count)
                {
                    if (near == 0)
                    {
                        var expected = new Vector<byte>((byte)value);
                        for (; run <= count - Vector<byte>.Count; run += Vector<byte>.Count)
                        {
                            if (!Vector.EqualsAll(new Vector<byte>(_samples, start + run), expected)) { break; }
                        }
                    }
                    else
                    {
                        var lower = new Vector<byte>((byte)Math.Max(0, value - near));
                        var upper = new Vector<byte>((byte)Math.Min(255, value + near));
                        for (; run <= count - Vector<byte>.Count; run += Vector<byte>.Count)
                        {
                            var values = new Vector<byte>(_samples, start + run);
                            var inside = Vector.BitwiseAnd(Vector.GreaterThanOrEqual(values, lower), Vector.LessThanOrEqual(values, upper));
                            if (!Vector.EqualsAll(inside, new Vector<byte>(255))) { break; }
                        }
                    }
                }
                while (run < count && Math.Abs(Read(start + run * step) - value) <= near) { run++; }
                return run;
            }
        }
        internal readonly struct WordSampleSource : ISampleSource
        {
            private readonly byte[] _samples;
            internal WordSampleSource(byte[] samples) { _samples = samples; }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public int Read(int index)
            {
                ref var sample = ref Unsafe.Add(ref MemoryMarshal.GetReference(_samples.AsSpan()), index * 2);
                return BitConverter.IsLittleEndian
                    ? Unsafe.ReadUnaligned<ushort>(ref sample)
                    : sample | (Unsafe.Add(ref sample, 1) << 8);
            }
        }
    }
}

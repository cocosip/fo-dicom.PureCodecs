using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsScanDecoder
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _components;
        private readonly JpegLsInterleaveMode _interleave;
        private readonly JpegLsTraits _traits;

        internal JpegLsScanDecoder(int width, int height, int components, JpegLsInterleaveMode interleave, JpegLsTraits traits)
        {
            _width = width;
            _height = height;
            _components = components;
            _interleave = interleave;
            _traits = traits;
        }

        internal void Decode<TSink>(ArraySegment<byte> data, uint restartInterval, TSink sink, int firstComponent)
            where TSink : struct, ISampleSink
        {
            var reader = new JpegLsGolombCodeReader(data);
            var rowLength = checked(_width + 2);
            var scratchLength = checked(rowLength * _components * 2);
            var scratch = ArrayPool<int>.Shared.Rent(scratchLength);
            try
            {
                var line = 0;
                var restart = 0;
                while (line < _height)
                {
                    var end = restartInterval == 0 ? _height : line + (int)Math.Min(restartInterval, (uint)(_height - line));
                    Array.Clear(scratch, 0, scratchLength);
                    var rows = JpegLsRowState.Create(rowLength, _components, _interleave, _traits);
                    if (_traits.MaximumSampleValue == 255 && _traits.ResetThreshold == 64)
                    {
                        if (_traits.NearLossless == 0) { DecodeInterval<LosslessByteMode, TSink>(reader, scratch, rows, line, end, sink, firstComponent); }
                        else { DecodeInterval<NearByteMode, TSink>(reader, scratch, rows, line, end, sink, firstComponent); }
                    }
                    else if (_traits.MaximumSampleValue > 4095)
                    {
                        if (_traits.NearLossless == 0 && (_traits.MaximumSampleValue & (_traits.MaximumSampleValue + 1)) == 0)
                        {
                            DecodeInterval<WideLosslessMode, TSink>(reader, scratch, rows, line, end, sink, firstComponent);
                        }
                        else { DecodeInterval<WideGeneralMode, TSink>(reader, scratch, rows, line, end, sink, firstComponent); }
                    }
                    else if (_traits.NearLossless == 0 && (_traits.MaximumSampleValue & (_traits.MaximumSampleValue + 1)) == 0)
                    {
                        DecodeInterval<LosslessMode, TSink>(reader, scratch, rows, line, end, sink, firstComponent);
                    }
                    else
                    {
                        DecodeInterval<GeneralMode, TSink>(reader, scratch, rows, line, end, sink, firstComponent);
                    }
                    line = end;
                    if (line < _height)
                    {
                        reader.ReadRestartMarker((byte)(JpegLsMarker.RST0 + restart), line);
                        restart = (restart + 1) & 7;
                    }
                }
                reader.RejectTrailingRestartMarker();
            }
            finally
            {
                ArrayPool<int>.Shared.Return(scratch);
            }
        }

        private void DecodeInterval<TMode, TSink>(JpegLsGolombCodeReader reader, int[] scratch, JpegLsRowState[] rows,
            int start, int end, TSink sink, int firstComponent)
            where TMode : struct, ICodingMode where TSink : struct, ISampleSink
        {
            if (_interleave == JpegLsInterleaveMode.None || _components == 1)
            {
                if (default(TMode).IsByte && _components == 1 && typeof(TSink) == typeof(ByteSampleSink))
                {
                    var bytes = Unsafe.As<TSink, ByteSampleSink>(ref sink).MonoBytes;
                    if (bytes != null)
                    {
                        var previous = MemoryMarshal.AsBytes(scratch.AsSpan()).Slice(0, _width + 2);
                        for (var y = start; y < end; y++)
                        {
                            var output = bytes.AsSpan(y * _width, _width);
                            var corner = previous[1];
                            DecodeLine<TMode, byte>(reader, output, ref previous[0], rows[0]);
                            output.CopyTo(previous.Slice(1));
                            previous[0] = corner;
                            previous[_width + 1] = output[_width - 1];
                        }
                        return;
                    }
                }
                for (var component = 0; component < rows.Length; component++)
                {
                    var row = rows[component];
                    for (var y = start; y < end; y++)
                    {
                        PrepareRow(scratch, row);
                        DecodeComponentLine<TMode>(reader, scratch, row);
                        sink.WriteLine(scratch.AsSpan(row.Current + 1, _width), component + firstComponent, y);
                        row.Swap();
                    }
                }
                return;
            }
            if (_interleave != JpegLsInterleaveMode.Line && _interleave != JpegLsInterleaveMode.Sample)
            {
                throw new DicomCodecException($"JPEG-LS interleave mode {_interleave} is not supported.");
            }
            for (var y = start; y < end; y++)
            {
                foreach (var row in rows) { PrepareRow(scratch, row); }
                if (_interleave == JpegLsInterleaveMode.Sample)
                {
                    DecodeSampleLine<TMode>(reader, scratch, rows);
                }
                else
                {
                    foreach (var row in rows) { DecodeComponentLine<TMode>(reader, scratch, row); }
                }
                if (typeof(TSink) == typeof(ByteSampleSink)
                    && Unsafe.As<TSink, ByteSampleSink>(ref sink).TryWriteRgb8(scratch, rows, y))
                {
                    foreach (var row in rows) { row.Swap(); }
                    continue;
                }
                for (var component = 0; component < rows.Length; component++)
                {
                    var row = rows[component];
                    sink.WriteLine(scratch.AsSpan(row.Current + 1, _width), component + firstComponent, y);
                    row.Swap();
                }
            }
        }

        private void PrepareRow(int[] scratch, JpegLsRowState row)
        {
            // The left neighbor above the first pixel belongs to the line two rows earlier.
            scratch[row.Previous] = scratch[row.Current + 1];
            scratch[row.Current] = scratch[row.Previous + 1];
            scratch[row.Previous + _width + 1] = scratch[row.Previous + _width];
        }

        private void DecodeComponentLine<TMode>(JpegLsGolombCodeReader reader, int[] scratch, JpegLsRowState row)
            where TMode : struct, ICodingMode
        {
            DecodeLine<TMode, int>(reader, scratch.AsSpan(row.Current + 1, _width), ref scratch[row.Previous], row);
        }

        private void DecodeLine<TMode, TSample>(JpegLsGolombCodeReader reader, Span<TSample> output, ref TSample previous, JpegLsRowState row)
            where TMode : struct, ICodingMode where TSample : struct
        {
            ref var current = ref MemoryMarshal.GetReference(output);
            var model = row.Model;
            ref var gradients = ref model.ZeroGradient;
            ref var contexts = ref model.GetReconstructedContext(0);
            var left = Sample(ref previous, 1);
            var horizontal = Quantize<TMode>(model, ref gradients, left - Sample(ref previous, 0));
            reader.GetCache(out var cache, out var remaining);
            var x = 1;
            while (x <= _width)
            {
                var above = Sample(ref previous, x);
                var corner = Sample(ref previous, x - 1);
                var next = Quantize<TMode>(model, ref gradients, Sample(ref previous, x + 1) - above);
                var id = (next * 9 + horizontal) * 9 + Quantize<TMode>(model, ref gradients, corner - left);
                horizontal = next;
                if (id == 0)
                {
                    var run = row.Scanner.DecodeRunLength(reader, _width - x + 1, ref cache, ref remaining);
                    if (run == 1) { Unsafe.Add(ref current, x - 1) = ToSample<TSample>(left); }
                    else if (run > 1) { output.Slice(x - 1, run).Fill(ToSample<TSample>(left)); }
                    x += run;
                    if (x <= _width)
                    {
                        left = DecodeInterruption<TMode>(reader, row.Scanner, left, Sample(ref previous, x), false, ref cache, ref remaining);
                        Unsafe.Add(ref current, x++ - 1) = ToSample<TSample>(left);
                        row.Scanner.DecrementRunIndex();
                    }
                    if (x <= _width && run != 0)
                    {
                        horizontal = Quantize<TMode>(model, ref gradients, Sample(ref previous, x) - Sample(ref previous, x - 1));
                    }
                    continue;
                }
                if (above == corner && next == 0 && Sample(ref previous, x + 1) == above)
                {
                    if (default(TMode).IsLossless && default(TMode).IsByte)
                    {
                        // Along a constant previous line, prediction is left and only one gradient varies.
                        do
                        {
                            var count = RepeatByteSample(ref contexts, id, ref previous, x, above, left,
                                _width - x + 1, ref cache, ref remaining);
                            if (count > 0)
                            {
                                output.Slice(x - 1, count).Fill(ToSample<TSample>(left));
                                x += count;
                                if (x > _width || Sample(ref previous, x + 1) != above) { break; }
                            }
                            left = DecodeRegular<TMode>(reader, ref contexts, id, left, ref cache, ref remaining);
                            Unsafe.Add(ref current, x - 1) = ToSample<TSample>(left);
                            x++;
                            if (x > _width || Sample(ref previous, x + 1) != above) { break; }
                            id = Unsafe.Add(ref gradients, above - left);
                        }
                        while (id != 0);
                        continue;
                    }
                    if ((cache >> 60) == 15)
                    {
                        var count = DecodeConstantPixels(ref contexts, id, ref previous, x, above, _width,
                            _traits, cache, remaining);
                        if (count != 0)
                        {
                            output.Slice(x - 1, count).Fill(ToSample<TSample>(left));
                            cache <<= count;
                            remaining -= count;
                            x += count;
                            continue;
                        }
                    }
                }
                left = DecodeRegular<TMode>(reader, ref contexts, id, JpegLsPredictor.Predict(left, above, corner), ref cache, ref remaining);
                Unsafe.Add(ref current, x++ - 1) = ToSample<TSample>(left);
            }
            reader.SetCache(cache, remaining);
        }

        private static int DecodeConstantPixels<TSample>(ref JpegLsRegularContextState contexts, int id,
            ref TSample previous, int x, int above, int width, JpegLsTraits traits, ulong cache, int remaining) where TSample : struct
        {
            ref var context = ref Unsafe.Add(ref contexts, Math.Abs(id));
            if (context.GetGolombParameter() != 0 || context.C != 0 || context.GetErrorCorrection(0, traits.NearLossless) != 0) { return 0; }
            var limit = Math.Min(Math.Min(remaining, 32), Math.Min(width - x + 1, traits.ResetThreshold - context.N));
            var count = 0;
            while (count < limit && (long)cache < 0 && Sample(ref previous, x + count + 1) == above)
            {
                count++;
                cache <<= 1;
            }
            context.AddZeroErrors(count);
            return count;
        }

        private static int RepeatByteSample<TSample>(ref JpegLsRegularContextState contexts, int id, ref TSample previous,
            int x, int above, int left, int limit, ref ulong cache, ref int remaining) where TSample : struct
        {
            if (limit < 4 || remaining < 4 || Sample(ref previous, x + 3) != above) { return 0; }
            var sign = id >> 31;
            ref var context = ref Unsafe.Add(ref contexts, (id ^ sign) - sign);
            var k = context.GetGolombParameter();
            if (k > 1) { return 0; }
            var prediction = Math.Min(255, Math.Max(0, left + ((context.C ^ sign) - sign)));
            var error = ((left - prediction) ^ sign) - sign;
            if (error != 0 && error != -1) { return 0; }

            // For either error B remains in [1-N, 0] as N grows, so C is unchanged.
            // Bound the batch to keep k, the error mapping and the RESET interval constant.
            limit = Math.Min(limit, 64 - context.N);
            var corrected = error;
            if (k == 0)
            {
                var balance = 2 * context.B + context.N;
                if (balance <= 0)
                {
                    corrected = ~corrected;
                    if (error == 0) { limit = Math.Min(limit, 1 - balance); }
                }
                else if (error == -1) { limit = Math.Min(limit, balance); }
            }
            else if (error == 0) { limit = Math.Min(limit, context.A - context.N - 1); }
            var bits = k == 0 && corrected == 0 ? 1 : 2;
            var pattern = bits == 1 || (k == 1 && corrected == -1) ? ulong.MaxValue
                : k == 1 ? 0xAAAAAAAAAAAAAAAAUL : 0x5555555555555555UL;
            var mismatch = (uint)((cache ^ pattern) >> 32);
            var matchingBits = mismatch == 0 ? 32 : JpegLsGolombCodeReader.CountLeadingZeros(mismatch);
            limit = Math.Min(limit, Math.Min(remaining, matchingBits) >> (bits - 1));
            var count = 0;
            while (count < limit && Sample(ref previous, x + count + 1) == above) { count++; }
            if (count == 0) { return 0; }
            context.AddRepeatedErrors(count, error);
            cache <<= count * bits;
            remaining -= count * bits;
            return count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Sample<TSample>(ref TSample first, int index) where TSample : struct
        {
            ref var sample = ref Unsafe.Add(ref first, index);
            return typeof(TSample) == typeof(byte) ? Unsafe.As<TSample, byte>(ref sample) : Unsafe.As<TSample, int>(ref sample);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static TSample ToSample<TSample>(int sample) where TSample : struct
        {
            if (typeof(TSample) == typeof(int)) { return Unsafe.As<int, TSample>(ref sample); }
            var value = (byte)sample;
            return Unsafe.As<byte, TSample>(ref value);
        }

        private void DecodeSampleLine<TMode>(JpegLsGolombCodeReader reader, int[] scratch, JpegLsRowState[] rows)
            where TMode : struct, ICodingMode
        {
            ref var origin = ref MemoryMarshal.GetReference(scratch.AsSpan());
            var model = rows[0].Model;
            ref var gradients = ref model.ZeroGradient;
            ref var contexts = ref model.GetReconstructedContext(0);
            var scanner = rows[0].Scanner;
            var x = 1;
            reader.GetCache(out var cache, out var remaining);
            while (x <= _width)
            {
                var id0 = ContextAt<TMode>(ref origin, ref gradients, rows[0], x);
                var id1 = ContextAt<TMode>(ref origin, ref gradients, rows[1], x);
                var id2 = ContextAt<TMode>(ref origin, ref gradients, rows[2], x);
                if ((id0 | id1 | id2) == 0)
                {
                    var run = scanner.DecodeRunLength(reader, _width - x + 1, ref cache, ref remaining);
                    foreach (var row in rows)
                    {
                        var left = Unsafe.Add(ref origin, row.Current + x - 1);
                        if (run == 1) { Unsafe.Add(ref origin, row.Current + x) = left; }
                        else if (run > 1) { scratch.AsSpan(row.Current + x, run).Fill(left); }
                        if (x + run <= _width)
                        {
                            Unsafe.Add(ref origin, row.Current + x + run) = DecodeInterruption<TMode>(reader, scanner, left,
                                Unsafe.Add(ref origin, row.Previous + x + run), true, ref cache, ref remaining);
                        }
                    }
                    x += run;
                    if (x <= _width) { scanner.DecrementRunIndex(); x++; }
                    continue;
                }
                // Consume each component before acquiring the next context: all three share adaptive statistics.
                for (var component = 0; component < 3; component++)
                {
                    var row = rows[component];
                    var current = row.Current + x;
                    var previous = row.Previous + x;
                    var prediction = JpegLsPredictor.Predict(Unsafe.Add(ref origin, current - 1),
                        Unsafe.Add(ref origin, previous), Unsafe.Add(ref origin, previous - 1));
                    var id = component == 0 ? id0 : component == 1 ? id1 : id2;
                    Unsafe.Add(ref origin, current) = DecodeRegular<TMode>(reader, ref contexts, id, prediction, ref cache, ref remaining);
                }
                x++;
            }
            reader.SetCache(cache, remaining);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ContextAt<TMode>(ref int origin, ref sbyte gradients, JpegLsRowState row, int x)
            where TMode : struct, ICodingMode
        {
            // x is in [1, width]; both row offsets address width + 2 initialized padding slots.
            var previous = row.Previous + x;
            var above = Unsafe.Add(ref origin, previous);
            var corner = Unsafe.Add(ref origin, previous - 1);
            var model = row.Model;
            return (Quantize<TMode>(model, ref gradients, Unsafe.Add(ref origin, previous + 1) - above) * 9 + Quantize<TMode>(model, ref gradients, above - corner)) * 9
                + Quantize<TMode>(model, ref gradients, corner - Unsafe.Add(ref origin, row.Current + x - 1));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int DecodeRegular<TMode>(JpegLsGolombCodeReader reader, ref JpegLsRegularContextState contexts, int id, int prediction,
            ref ulong cache, ref int remaining) where TMode : struct, ICodingMode
        {
            var sign = id >> 31;
            ref var context = ref Unsafe.Add(ref contexts, (id ^ sign) - sign);
            var parameter = context.GetGolombParameter();
            var maximum = default(TMode).IsByte ? 255 : _traits.MaximumSampleValue;
            prediction += (context.C ^ sign) - sign;
            if ((uint)prediction > (uint)maximum) { prediction = maximum & ~(prediction >> 31); }
            if (default(TMode).IsByte && default(TMode).IsLossless && parameter == 0 && (long)cache < 0
                && context.N < 64 && context.GetErrorCorrection(0, 0) == 0)
            {
                cache <<= 1;
                remaining--;
                context.AddZeroErrors(1);
                return prediction;
            }
            var mapped = reader.DecodeMappedValue(parameter, default(TMode).IsByte ? 32 : _traits.Limit,
                default(TMode).IsByte && default(TMode).IsLossless ? 8 : _traits.QuantizedBitsPerPixel, ref cache, ref remaining);
            var error = (mapped >> 1) ^ -(mapped & 1);
            if (parameter == 0) { error ^= context.GetErrorCorrection(0, default(TMode).IsLossless ? 0 : _traits.NearLossless); }
            context.Update(error, default(TMode).IsLossless ? 0 : _traits.NearLossless, default(TMode).IsByte ? 64 : _traits.ResetThreshold);
            return Reconstruct<TMode>(prediction, (error ^ sign) - sign);
        }

        private int DecodeInterruption<TMode>(JpegLsGolombCodeReader reader, JpegLsRunModeScanner scanner, int left, int above, bool sampleInterleaved, ref ulong cache, ref int remaining)
            where TMode : struct, ICodingMode
        {
            var same = !sampleInterleaved && Math.Abs(left - above) <= _traits.NearLossless;
            var error = scanner.DecodeRunInterruption(reader, scanner.RunInterruptionContexts[same ? 1 : 0], ref cache, ref remaining);
            return Reconstruct<TMode>(same ? left : above, same || above >= left ? error : -error);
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

        private interface ICodingMode { bool IsLossless { get; } bool IsByte { get; } }
        private readonly struct LosslessByteMode : ICodingMode { public bool IsLossless => true; public bool IsByte => true; }
        private readonly struct NearByteMode : ICodingMode { public bool IsLossless => false; public bool IsByte => true; }
        private readonly struct LosslessMode : ICodingMode { public bool IsLossless => true; public bool IsByte => false; }
        private readonly struct GeneralMode : ICodingMode { public bool IsLossless => false; public bool IsByte => false; }
        private readonly struct WideLosslessMode : ICodingMode { public bool IsLossless => true; public bool IsByte => false; }
        private readonly struct WideGeneralMode : ICodingMode { public bool IsLossless => false; public bool IsByte => false; }

        internal interface ISampleSink
        {
            void WriteLine(ReadOnlySpan<int> samples, int component, int y);
        }

        internal readonly struct Int32SampleSink : ISampleSink
        {
            private readonly int[] _output;
            private readonly int _width;
            private readonly int _components;
            internal Int32SampleSink(int[] output, int width, int components) { _output = output; _width = width; _components = components; }
            public void WriteLine(ReadOnlySpan<int> samples, int component, int y)
            {
                if (_components == 1) { samples.CopyTo(_output.AsSpan(y * _width, _width)); return; }
                var offset = y * _width * _components + component;
                for (var x = 0; x < samples.Length; x++) { _output[offset + x * _components] = samples[x]; }
            }
        }

        internal readonly struct ByteSampleSink : ISampleSink
        {
            private readonly byte[] _output;
            private readonly int _width;
            private readonly int _height;
            private readonly int _components;
            private readonly int _bytesPerSample;
            private readonly bool _planar;
            internal byte[]? MonoBytes => _components == 1 && _bytesPerSample == 1 ? _output : null;
            internal ByteSampleSink(byte[] output, int width, int height, int components, int bytesPerSample, bool planar)
            {
                _output = output; _width = width; _height = height; _components = components; _bytesPerSample = bytesPerSample; _planar = planar;
            }
            internal bool TryWriteRgb8(int[] scratch, JpegLsRowState[] rows, int y)
            {
                if (_planar || _bytesPerSample != 1 || _components != 3 || rows.Length != 3) { return false; }
                ref var red = ref scratch[rows[0].Current + 1];
                ref var green = ref scratch[rows[1].Current + 1];
                ref var blue = ref scratch[rows[2].Current + 1];
                ref var output = ref _output[y * _width * 3];
                for (var x = 0; x < _width; x++)
                {
                    output = (byte)Unsafe.Add(ref red, x);
                    Unsafe.Add(ref output, 1) = (byte)Unsafe.Add(ref green, x);
                    Unsafe.Add(ref output, 2) = (byte)Unsafe.Add(ref blue, x);
                    output = ref Unsafe.Add(ref output, 3);
                }
                return true;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static Vector<int> LoadVector(ReadOnlySpan<int> samples, int offset)
            {
                return Unsafe.ReadUnaligned<Vector<int>>(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref MemoryMarshal.GetReference(samples), offset)));
            }
            public void WriteLine(ReadOnlySpan<int> samples, int component, int y)
            {
                var offset = _planar ? component * _width * _height + y * _width : y * _width * _components + component;
                var step = _planar ? 1 : _components;
                var x = 0;
                if (step == 1 && Vector.IsHardwareAccelerated)
                {
                    var lane = Vector<int>.Count;
                    if (_bytesPerSample == 1)
                    {
                        for (; x <= samples.Length - Vector<byte>.Count; x += Vector<byte>.Count)
                        {
                            var low = Vector.Narrow(LoadVector(samples, x), LoadVector(samples, x + lane));
                            var high = Vector.Narrow(LoadVector(samples, x + 2 * lane), LoadVector(samples, x + 3 * lane));
                            Vector.AsVectorByte(Vector.Narrow(low, high)).CopyTo(_output, offset + x);
                        }
                    }
                    else if (BitConverter.IsLittleEndian)
                    {
                        for (; x <= samples.Length - Vector<short>.Count; x += Vector<short>.Count)
                        {
                            var values = Vector.Narrow(LoadVector(samples, x), LoadVector(samples, x + lane));
                            Vector.AsVectorByte(values).CopyTo(_output, (offset + x) * 2);
                        }
                    }
                }
                if (_bytesPerSample == 1)
                {
                    for (; x < samples.Length; x++) { _output[offset + x * step] = (byte)samples[x]; }
                }
                else
                {
                    for (; x < samples.Length; x++)
                    {
                        var index = (offset + x * step) * 2;
                        _output[index] = (byte)samples[x];
                        _output[index + 1] = (byte)(samples[x] >> 8);
                    }
                }
            }
        }
    }
}

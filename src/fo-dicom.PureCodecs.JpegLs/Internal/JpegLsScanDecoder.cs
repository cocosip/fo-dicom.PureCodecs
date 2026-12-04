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
            ref var origin = ref MemoryMarshal.GetReference(scratch.AsSpan());
            ref var current = ref Unsafe.Add(ref origin, row.Current);
            ref var previous = ref Unsafe.Add(ref origin, row.Previous);
            var model = row.Model;
            ref var gradients = ref MemoryMarshal.GetReference(model.GradientTable.AsSpan());
            ref var contexts = ref model.GetReconstructedContext(0);
            var left = current;
            var horizontal = Quantize<TMode>(model, ref gradients, Unsafe.Add(ref previous, 1) - previous);
            reader.GetCache(out var cache, out var remaining);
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
                    var run = row.Scanner.DecodeRunLength(reader, _width - x + 1, ref cache, ref remaining);
                    if (run == 1) { Unsafe.Add(ref current, x) = left; }
                    else if (run > 1) { scratch.AsSpan(row.Current + x, run).Fill(left); }
                    x += run;
                    if (x <= _width)
                    {
                        left = DecodeInterruption<TMode>(reader, row.Scanner, left, Unsafe.Add(ref previous, x), false, ref cache, ref remaining);
                        Unsafe.Add(ref current, x++) = left;
                        row.Scanner.DecrementRunIndex();
                    }
                    if (x <= _width && run != 0)
                    {
                        horizontal = Quantize<TMode>(model, ref gradients, Unsafe.Add(ref previous, x) - Unsafe.Add(ref previous, x - 1));
                    }
                    continue;
                }
                left = DecodeRegular<TMode>(reader, ref contexts, id, JpegLsPredictor.Predict(left, above, corner), ref cache, ref remaining);
                Unsafe.Add(ref current, x++) = left;
            }
            reader.SetCache(cache, remaining);
        }

        private void DecodeSampleLine<TMode>(JpegLsGolombCodeReader reader, int[] scratch, JpegLsRowState[] rows)
            where TMode : struct, ICodingMode
        {
            ref var origin = ref MemoryMarshal.GetReference(scratch.AsSpan());
            var model = rows[0].Model;
            ref var gradients = ref MemoryMarshal.GetReference(model.GradientTable.AsSpan());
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
            prediction = Math.Max(0, Math.Min(default(TMode).IsByte ? 255 : _traits.MaximumSampleValue,
                prediction + ((context.C ^ sign) - sign)));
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
            // Byte modes select MAXVAL=255 before entering the scan; reconstructed differences fit this table.
            return default(TMode).IsByte ? Unsafe.Add(ref gradients, difference + 255) : model.QuantizeReconstructedGradient(difference);
        }

        private interface ICodingMode { bool IsLossless { get; } bool IsByte { get; } }
        private readonly struct LosslessByteMode : ICodingMode { public bool IsLossless => true; public bool IsByte => true; }
        private readonly struct NearByteMode : ICodingMode { public bool IsLossless => false; public bool IsByte => true; }
        private readonly struct LosslessMode : ICodingMode { public bool IsLossless => true; public bool IsByte => false; }
        private readonly struct GeneralMode : ICodingMode { public bool IsLossless => false; public bool IsByte => false; }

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
            internal ByteSampleSink(byte[] output, int width, int height, int components, int bytesPerSample, bool planar)
            {
                _output = output; _width = width; _height = height; _components = components; _bytesPerSample = bytesPerSample; _planar = planar;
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

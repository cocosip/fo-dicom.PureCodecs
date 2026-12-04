using System.Runtime.CompilerServices;
using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Numerics;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsScanCodec
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _componentCount;
        private readonly int _bitsPerSample;
        private readonly int _nearLossless;
        private readonly int _maximumSampleValue;
        private readonly JpegLsInterleaveMode _interleaveMode;
        private readonly JpegLsTraits _traits;

        public JpegLsScanCodec(int width, int height, int componentCount, int bitsPerSample, int nearLossless)
            : this(width, height, componentCount, bitsPerSample, nearLossless, JpegLsInterleaveMode.None)
        {
        }

        public JpegLsScanCodec(int width, int height, int componentCount, int bitsPerSample, int nearLossless, JpegLsInterleaveMode interleaveMode)
            : this(width, height, componentCount, bitsPerSample, nearLossless, interleaveMode, preset: null)
        {
        }

        public JpegLsScanCodec(
            int width,
            int height,
            int componentCount,
            int bitsPerSample,
            int nearLossless,
            JpegLsInterleaveMode interleaveMode,
            JpegLsPresetCodingParameters? preset)
        {
            if (width <= 0 || height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "JPEG-LS dimensions must be positive.");
            }

            if (componentCount != 1 && componentCount != 3)
            {
                throw new DicomCodecException("JPEG-LS supports only 1 or 3 components.");
            }

            if (bitsPerSample < 2 || bitsPerSample > 16)
            {
                throw new DicomCodecException($"JPEG-LS bits per sample {bitsPerSample} is not supported.");
            }

            if (nearLossless < 0 || nearLossless > 255)
            {
                throw new DicomCodecException($"JPEG-LS NEAR value {nearLossless} is not supported.");
            }

            _width = width;
            _height = height;
            _componentCount = componentCount;
            _bitsPerSample = bitsPerSample;
            _nearLossless = nearLossless;
            var precisionMaximum = (1 << bitsPerSample) - 1;
            if (preset != null && preset.MaximumSampleValue > precisionMaximum)
            {
                throw new DicomCodecException("JPEG-LS preset MAXVAL exceeds the frame precision.");
            }

            _traits = preset == null
                ? JpegLsTraits.CreateDefault(precisionMaximum, nearLossless, resetThreshold: 64)
                : JpegLsTraits.CreateCustom(
                    preset.MaximumSampleValue,
                    nearLossless,
                    preset.Reset,
                    preset.Threshold1,
                    preset.Threshold2,
                    preset.Threshold3);
            _maximumSampleValue = _traits.MaximumSampleValue;
            _interleaveMode = interleaveMode;
        }

        public byte[] Encode(int[] samples)
        {
            return Encode(samples, ownsSamples: false);
        }

        internal byte[] Encode(int[] samples, bool ownsSamples)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            var sampleCount = checked(_width * _height * _componentCount);
            if (samples.Length < sampleCount || (!ownsSamples && samples.Length != sampleCount))
            {
                throw new DicomCodecException("JPEG-LS scan sample count does not match frame dimensions.");
            }

            // Lossless reconstruction preserves each private input sample. Near-lossless RGB runs
            // can examine a pixel more than once, so their original samples must remain separate.
            var reuseSamples = ownsSamples && UseLosslessMode;
            var reconstructed = reuseSamples ? samples : ArrayPool<int>.Shared.Rent(sampleCount);
            try
            {
                if (!reuseSamples) { Array.Copy(samples, reconstructed, sampleCount); }
                return EncodeCore(samples, reconstructed);
            }
            finally
            {
                if (!reuseSamples) { ArrayPool<int>.Shared.Return(reconstructed); }
            }
        }

        private byte[] EncodeCore(int[] samples, int[] reconstructed)
        {
            var writer = new JpegLsGolombCodeWriter();

            var states = CreateComponentStates();
            if (_interleaveMode == JpegLsInterleaveMode.Sample)
            {
                EncodeSampleInterleaved(writer, samples, reconstructed, states);
                return writer.ToArray();
            }

            foreach (var state in CreateProcessingOrder(states))
            {
                if (UseLosslessMode)
                {
                    EncodeComponent<LosslessMode>(writer, samples, reconstructed, state);
                }
                else
                {
                    EncodeComponent<GeneralMode>(writer, samples, reconstructed, state);
                }
            }

            return writer.ToArray();
        }

        public int[] Decode(byte[] scanData)
        {
            return Decode(scanData, restartInterval: 0);
        }

        public int[] Decode(byte[] scanData, uint restartInterval)
        {
            if (scanData == null) { throw new ArgumentNullException(nameof(scanData)); }
            return Decode(new ArraySegment<byte>(scanData), restartInterval);
        }

        internal int[] Decode(ArraySegment<byte> scanData, uint restartInterval)
        {
            var samples = new int[checked(_width * _height * _componentCount)];
            DecodeInto(scanData, samples, restartInterval);
            return samples;
        }

        internal void DecodeInto(byte[] scanData, int[] samples, uint restartInterval = 0)
        {
            if (scanData == null)
            {
                throw new ArgumentNullException(nameof(scanData));
            }

            DecodeInto(new ArraySegment<byte>(scanData), samples, restartInterval);
        }

        internal void DecodeInto(ArraySegment<byte> scanData, int[] samples, uint restartInterval = 0)
        {
            if (samples == null) { throw new ArgumentNullException(nameof(samples)); }
            if (samples.Length < checked(_width * _height * _componentCount))
            {
                throw new DicomCodecException("JPEG-LS decode buffer is smaller than the frame dimensions.");
            }
            var reader = new JpegLsGolombCodeReader(scanData);

            var line = 0;
            var restartMarkerIndex = 0;
            while (line < _height)
            {
                var linesInInterval = restartInterval == 0
                    ? _height - line
                    : (int)Math.Min((uint)(_height - line), restartInterval);
                var endLine = line + linesInInterval;
                var states = CreateComponentStates(line);
                if (_interleaveMode == JpegLsInterleaveMode.Sample)
                {
                    DecodeSampleInterleaved(reader, samples, states, line, endLine);
                }
                else
                {
                    foreach (var state in CreateProcessingOrder(states, line, endLine))
                    {
                        if (UseLosslessMode)
                        {
                            DecodeComponent<LosslessMode>(reader, samples, state);
                        }
                        else
                        {
                            DecodeComponent<GeneralMode>(reader, samples, state);
                        }
                    }
                }

                line = endLine;
                if (line < _height)
                {
                    reader.ReadRestartMarker((byte)(JpegLsMarker.RST0 + restartMarkerIndex), line);
                    restartMarkerIndex = (restartMarkerIndex + 1) & 7;
                }
            }

            reader.RejectTrailingRestartMarker();
        }

        private void EncodeComponent<TMode>(JpegLsGolombCodeWriter writer, int[] original, int[] reconstructed, ProcessingState state) where TMode : struct, ICodingMode
        {
            ref var originalStart = ref MemoryMarshal.GetReference(original.AsSpan());
            ref var reconstructedStart = ref MemoryMarshal.GetReference(reconstructed.AsSpan());
            for (var y = state.StartLine; y < state.EndLine; y++)
            {
                var step = _componentCount;
                var index = y * _width * step + state.Component;
                var aboveIndex = index - _width * step;
                var hasPreviousLine = HasPreviousLine(state, y);
                var left = state.PreviousLineFirstSample;
                var above = hasPreviousLine ? left : 0;
                var aboveLeft = state.PreviousPreviousLineFirstSample;
                var horizontal = state.Model.QuantizeGradient(above - aboveLeft);
                var x = 0;
                while (x < _width)
                {
                    var aboveRight = hasPreviousLine && x + 1 < _width
                        ? Unsafe.Add(ref reconstructedStart, aboveIndex + step) : above;
                    ref var context = ref state.Model.GetContext(left, above, aboveLeft, aboveRight, ref horizontal, out var sign, out var predicted);
                    if (state.Model.IsRunContext(context))
                    {
                        var count = EncodeRunMode(writer, state, original, reconstructed, x, y, left);
                        x += count;
                        index += count * step;
                        aboveIndex += count * step;
                        left = Unsafe.Add(ref reconstructedStart, index - step);
                        aboveLeft = hasPreviousLine ? Unsafe.Add(ref reconstructedStart, aboveIndex - step) : 0;
                        above = hasPreviousLine && x < _width ? Unsafe.Add(ref reconstructedStart, aboveIndex) : 0;
                        horizontal = state.Model.QuantizeGradient(above - aboveLeft);
                        continue;
                    }

                    var parameter = context.GetGolombParameter();
                    var correctedPrediction = _traits.CorrectPrediction(predicted + ApplySign(context.C, sign));
                    var errorValue = ComputeRegularError<TMode>(ApplySign(Unsafe.Add(ref originalStart, index) - correctedPrediction, sign));
                    var mappedError = MapErrorValue(context.GetErrorCorrection(parameter, default(TMode).IsLossless ? 0 : _nearLossless) ^ errorValue);

                    writer.EncodeMappedValue(parameter, mappedError, _traits.Limit, _traits.QuantizedBitsPerPixel);
                    context.Update(errorValue, default(TMode).IsLossless ? 0 : _nearLossless, _traits.ResetThreshold);
                    left = ReconstructRegular<TMode>(correctedPrediction, ApplySign(errorValue, sign));
                    Unsafe.Add(ref reconstructedStart, index) = left;
                    aboveLeft = above;
                    above = aboveRight;
                    index += step;
                    aboveIndex += step;
                    x++;
                }

                state.UpdateLineEdge(Unsafe.Add(ref reconstructedStart, GetSampleIndex(0, y, state.Component)));
            }
        }

        private void DecodeComponent<TMode>(JpegLsGolombCodeReader reader, int[] samples, ProcessingState state) where TMode : struct, ICodingMode
        {
            ref var samplesStart = ref MemoryMarshal.GetReference(samples.AsSpan());
            for (var y = state.StartLine; y < state.EndLine; y++)
            {
                var step = _componentCount;
                var index = y * _width * step + state.Component;
                var aboveIndex = index - _width * step;
                var hasPreviousLine = HasPreviousLine(state, y);
                var left = state.PreviousLineFirstSample;
                var above = hasPreviousLine ? left : 0;
                var aboveLeft = state.PreviousPreviousLineFirstSample;
                var horizontal = state.Model.QuantizeGradient(above - aboveLeft);
                var x = 0;
                while (x < _width)
                {
                    var aboveRight = hasPreviousLine && x + 1 < _width
                        ? Unsafe.Add(ref samplesStart, aboveIndex + step) : above;
                    ref var context = ref state.Model.GetContext(left, above, aboveLeft, aboveRight, ref horizontal, out var sign, out var predicted);
                    if (state.Model.IsRunContext(context))
                    {
                        var count = DecodeRunMode(reader, state, samples, x, y, left);
                        x += count;
                        index += count * step;
                        aboveIndex += count * step;
                        left = Unsafe.Add(ref samplesStart, index - step);
                        aboveLeft = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex - step) : 0;
                        above = hasPreviousLine && x < _width ? Unsafe.Add(ref samplesStart, aboveIndex) : 0;
                        horizontal = state.Model.QuantizeGradient(above - aboveLeft);

                        continue;
                    }

                    var parameter = context.GetGolombParameter();
                    var correctedPrediction = _traits.CorrectPrediction(predicted + ApplySign(context.C, sign));
                    var mappedError = reader.DecodeMappedValue(parameter, _traits.Limit, _traits.QuantizedBitsPerPixel);
                    var errorValue = UnmapErrorValue(mappedError);
                    if (parameter == 0)
                    {
                        errorValue ^= context.GetErrorCorrection(parameter, default(TMode).IsLossless ? 0 : _nearLossless);
                    }

                    context.Update(errorValue, default(TMode).IsLossless ? 0 : _nearLossless, _traits.ResetThreshold);

                    var sample = ReconstructRegular<TMode>(correctedPrediction, ApplySign(errorValue, sign));
                    Unsafe.Add(ref samplesStart, index) = sample;
                    left = sample;
                    aboveLeft = above;
                    above = aboveRight;
                    index += step;
                    aboveIndex += step;
                    x++;
                }

                state.UpdateLineEdge(Unsafe.Add(ref samplesStart, GetSampleIndex(0, y, state.Component)));
            }
        }

        private void EncodeSampleInterleaved(
            JpegLsGolombCodeWriter writer,
            int[] original,
            int[] reconstructed,
            ProcessingState[] states)
        {
            if (states.Length == 3)
            {
                if (UseLosslessMode) { ProcessRgbSamples<LosslessMode, EncodeOperation>(writer, null, original, reconstructed, states, 0, _height); }
                else { ProcessRgbSamples<GeneralMode, EncodeOperation>(writer, null, original, reconstructed, states, 0, _height); }
                return;
            }
            for (var y = 0; y < _height; y++)
            {
                for (var x = 0; x < _width; x++)
                {
                    var firstState = states[0];
                    GetNeighbors(reconstructed, firstState, x, y, out var left, out var above, out var aboveLeft, out var aboveRight);
                    ref var context = ref firstState.Model.GetContext(left, above, aboveLeft, aboveRight, out var sign, out var predicted);
                    if (firstState.Model.IsRunContext(context)
                        && IsSampleRunMode(reconstructed, states, x, y, startStateIndex: 1))
                    {
                        x += EncodeSampleRunMode(writer, original, reconstructed, states, x, y) - 1;
                        continue;
                    }

                    EncodeRegularSample<GeneralMode>(writer, original, reconstructed, firstState, GetSampleIndex(x, y, firstState.Component), ref context, sign, predicted);
                    for (var stateIndex = 1; stateIndex < states.Length; stateIndex++)
                    {
                        EncodeRegularSample(writer, original, reconstructed, states[stateIndex], x, y);
                    }
                }

                foreach (var state in states)
                {
                    state.UpdateLineEdge(reconstructed[GetSampleIndex(0, y, state.Component)]);
                }
            }
        }

        private void DecodeSampleInterleaved(
            JpegLsGolombCodeReader reader,
            int[] samples,
            ProcessingState[] states,
            int startLine,
            int endLine)
        {
            if (states.Length == 3)
            {
                if (UseLosslessMode) { ProcessRgbSamples<LosslessMode, DecodeOperation>(null, reader, null, samples, states, startLine, endLine); }
                else { ProcessRgbSamples<GeneralMode, DecodeOperation>(null, reader, null, samples, states, startLine, endLine); }
                return;
            }
            for (var y = startLine; y < endLine; y++)
            {
                for (var x = 0; x < _width; x++)
                {
                    var firstState = states[0];
                    GetNeighbors(samples, firstState, x, y, out var left, out var above, out var aboveLeft, out var aboveRight);
                    ref var context = ref firstState.Model.GetContext(left, above, aboveLeft, aboveRight, out var sign, out var predicted);
                    if (firstState.Model.IsRunContext(context) && IsSampleRunMode(samples, states, x, y, startStateIndex: 1))
                    {
                        x += DecodeSampleRunMode(reader, samples, states, x, y) - 1;
                        continue;
                    }

                    DecodeRegularSample<GeneralMode>(reader, samples, firstState, GetSampleIndex(x, y, firstState.Component), ref context, sign, predicted);
                    for (var stateIndex = 1; stateIndex < states.Length; stateIndex++)
                    {
                        DecodeRegularSample(reader, samples, states[stateIndex], x, y);
                    }
                }

                foreach (var state in states)
                {
                    state.UpdateLineEdge(samples[GetSampleIndex(0, y, state.Component)]);
                }
            }
        }

        private void ProcessRgbSamples<TMode, TOperation>(JpegLsGolombCodeWriter? writer, JpegLsGolombCodeReader? reader,
            int[]? original, int[] samples, ProcessingState[] states, int startLine, int endLine) where TMode : struct, ICodingMode where TOperation : struct, IScanOperation
        {
            ref var samplesStart = ref MemoryMarshal.GetReference(samples.AsSpan());
            var first = states[0];
            var second = states[1];
            var third = states[2];
            var model = first.Model;
            var stride = _width * 3;
            for (var y = startLine; y < endLine; y++)
            {
                var index = y * stride;
                var aboveIndex = index - stride;
                var hasPreviousLine = HasPreviousLine(first, y);
                var left0 = first.PreviousLineFirstSample;
                var left1 = second.PreviousLineFirstSample;
                var left2 = third.PreviousLineFirstSample;
                var above0 = hasPreviousLine ? left0 : 0;
                var above1 = hasPreviousLine ? left1 : 0;
                var above2 = hasPreviousLine ? left2 : 0;
                var corner0 = first.PreviousPreviousLineFirstSample;
                var corner1 = second.PreviousPreviousLineFirstSample;
                var corner2 = third.PreviousPreviousLineFirstSample;
                var horizontal0 = model.QuantizeGradient(above0 - corner0);
                var horizontal1 = model.QuantizeGradient(above1 - corner1);
                var horizontal2 = model.QuantizeGradient(above2 - corner2);
                var x = 0;
                while (x < _width)
                {
                    var next = hasPreviousLine && x + 1 < _width;
                    var right0 = next ? Unsafe.Add(ref samplesStart, aboveIndex + 3) : above0;
                    var right1 = next ? Unsafe.Add(ref samplesStart, aboveIndex + 4) : above1;
                    var right2 = next ? Unsafe.Add(ref samplesStart, aboveIndex + 5) : above2;
                    ref var context0 = ref model.GetContext(left0, above0, corner0, right0, ref horizontal0, out var sign0, out var prediction0);
                    ref var context1 = ref model.GetContext(left1, above1, corner1, right1, ref horizontal1, out var sign1, out var prediction1);
                    ref var context2 = ref model.GetContext(left2, above2, corner2, right2, ref horizontal2, out var sign2, out var prediction2);
                    if (model.IsRunContext(context0) && model.IsRunContext(context1) && model.IsRunContext(context2))
                    {
                        var count = default(TOperation).IsEncoding
                            ? EncodeSampleRunMode(writer!, original!, samples, states, x, y)
                            : DecodeSampleRunMode(reader!, samples, states, x, y);
                        x += count;
                        index += count * 3;
                        aboveIndex += count * 3;
                        if (x >= _width)
                        {
                            break;
                        }
                        left0 = Unsafe.Add(ref samplesStart, index - 3);
                        left1 = Unsafe.Add(ref samplesStart, index - 2);
                        left2 = Unsafe.Add(ref samplesStart, index - 1);
                        corner0 = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex - 3) : 0;
                        corner1 = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex - 2) : 0;
                        corner2 = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex - 1) : 0;
                        above0 = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex) : 0;
                        above1 = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex + 1) : 0;
                        above2 = hasPreviousLine ? Unsafe.Add(ref samplesStart, aboveIndex + 2) : 0;
                        horizontal0 = model.QuantizeGradient(above0 - corner0);
                        horizontal1 = model.QuantizeGradient(above1 - corner1);
                        horizontal2 = model.QuantizeGradient(above2 - corner2);
                        continue;
                    }
                    if (default(TOperation).IsEncoding)
                    {
                        EncodeRegularSample<TMode>(writer!, original!, samples, first, index, ref context0, sign0, prediction0);
                        EncodeRegularSample<TMode>(writer!, original!, samples, second, index + 1, ref context1, sign1, prediction1);
                        EncodeRegularSample<TMode>(writer!, original!, samples, third, index + 2, ref context2, sign2, prediction2);
                    }
                    else
                    {
                        DecodeRegularSample<TMode>(reader!, samples, first, index, ref context0, sign0, prediction0);
                        DecodeRegularSample<TMode>(reader!, samples, second, index + 1, ref context1, sign1, prediction1);
                        DecodeRegularSample<TMode>(reader!, samples, third, index + 2, ref context2, sign2, prediction2);
                    }
                    left0 = Unsafe.Add(ref samplesStart, index);
                    left1 = Unsafe.Add(ref samplesStart, index + 1);
                    left2 = Unsafe.Add(ref samplesStart, index + 2);
                    corner0 = above0;
                    corner1 = above1;
                    corner2 = above2;
                    above0 = right0;
                    above1 = right1;
                    above2 = right2;
                    index += 3;
                    aboveIndex += 3;
                    x++;
                }
                first.UpdateLineEdge(Unsafe.Add(ref samplesStart, y * stride));
                second.UpdateLineEdge(Unsafe.Add(ref samplesStart, y * stride + 1));
                third.UpdateLineEdge(Unsafe.Add(ref samplesStart, y * stride + 2));
            }
        }

        private bool IsSampleRunMode(int[] samples, ProcessingState[] states, int x, int y, int startStateIndex)
        {
            for (var stateIndex = startStateIndex; stateIndex < states.Length; stateIndex++)
            {
                var state = states[stateIndex];
                GetNeighbors(samples, state, x, y, out var left, out var above, out var aboveLeft, out var aboveRight);
                if (!IsRunMode(left, above, aboveLeft, aboveRight, _traits))
                {
                    return false;
                }
            }

            return true;
        }

        private int EncodeSampleRunMode(
            JpegLsGolombCodeWriter writer,
            int[] original,
            int[] reconstructed,
            ProcessingState[] states,
            int x,
            int y)
        {
            var scanner = states[0].Scanner;
            var runLength = 0;
            var rowOffset = (y * _width + x) * _componentCount;
            while (x + runLength < _width)
            {
                var isRunPixel = true;
                var sampleOffset = rowOffset + runLength * _componentCount;
                for (var stateIndex = 0; stateIndex < states.Length; stateIndex++)
                {
                    var state = states[stateIndex];
                    var index = sampleOffset + state.Component;
                    var left = x + runLength == 0
                        ? state.PreviousLineFirstSample
                        : reconstructed[index - _componentCount];
                    if (Math.Abs(original[index] - left) > _nearLossless)
                    {
                        isRunPixel = false;
                        break;
                    }

                    reconstructed[index] = left;
                }

                if (!isRunPixel)
                {
                    break;
                }

                runLength++;
            }

            var endOfLine = x + runLength == _width;
            scanner.EncodeRunLength(writer, runLength, endOfLine);
            if (endOfLine)
            {
                return runLength;
            }

            var interruptionX = x + runLength;
            var context = scanner.RunInterruptionContexts[0];
            foreach (var state in states)
            {
                GetNeighbors(reconstructed, state, interruptionX, y, out var left, out var above, out _, out _);
                var index = GetSampleIndex(interruptionX, y, state.Component);
                var errorValue = _traits.ComputeErrorValue((original[index] - above) * Sign(above - left));
                scanner.EncodeRunInterruption(writer, context, errorValue);
                reconstructed[index] = _traits.ComputeReconstructedSample(above, errorValue * Sign(above - left));
            }

            scanner.DecrementRunIndex();
            return runLength + 1;
        }

        private int DecodeSampleRunMode(
            JpegLsGolombCodeReader reader,
            int[] samples,
            ProcessingState[] states,
            int x,
            int y)
        {
            var scanner = states[0].Scanner;
            var runLength = scanner.DecodeRunLength(reader, _width - x);
            foreach (var state in states)
            {
                GetNeighbors(samples, state, x, y, out var left, out _, out _, out _);
                for (var index = 0; index < runLength; index++)
                {
                    samples[GetSampleIndex(x + index, y, state.Component)] = left;
                }
            }

            if (x + runLength >= _width)
            {
                return runLength;
            }

            var interruptionX = x + runLength;
            var context = scanner.RunInterruptionContexts[0];
            foreach (var state in states)
            {
                GetNeighbors(samples, state, interruptionX, y, out var left, out var above, out _, out _);
                var errorValue = scanner.DecodeRunInterruption(reader, context);
                samples[GetSampleIndex(interruptionX, y, state.Component)] = _traits.ComputeReconstructedSample(
                    above,
                    errorValue * Sign(above - left));
            }

            scanner.DecrementRunIndex();
            return runLength + 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EncodeRegularSample(
            JpegLsGolombCodeWriter writer,
            int[] original,
            int[] reconstructed,
            ProcessingState state,
            int x,
            int y)
        {
            GetNeighbors(reconstructed, state, x, y, out var left, out var above, out var aboveLeft, out var aboveRight);
            EncodeRegularSample(writer, original, reconstructed, state, x, y, left, above, aboveLeft, aboveRight);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EncodeRegularSample(
            JpegLsGolombCodeWriter writer,
            int[] original,
            int[] reconstructed,
            ProcessingState state,
            int x,
            int y,
            int left,
            int above,
            int aboveLeft,
            int aboveRight)
        {
            ref var context = ref state.Model.GetContext(left, above, aboveLeft, aboveRight, out var sign, out var predicted);
            var index = GetSampleIndex(x, y, state.Component);
            EncodeRegularSample<GeneralMode>(writer, original, reconstructed, state, index, ref context, sign, predicted);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EncodeRegularSample<TMode>(JpegLsGolombCodeWriter writer, int[] original, int[] reconstructed,
            ProcessingState state, int index, ref JpegLsRegularContextState context, int sign, int predicted) where TMode : struct, ICodingMode
        {
            var parameter = context.GetGolombParameter();
            var correctedPrediction = _traits.CorrectPrediction(predicted + ApplySign(context.C, sign));
            var errorValue = ComputeRegularError<TMode>(ApplySign(original[index] - correctedPrediction, sign));
            var mappedError = MapErrorValue(context.GetErrorCorrection(parameter, default(TMode).IsLossless ? 0 : _nearLossless) ^ errorValue);

            writer.EncodeMappedValue(parameter, mappedError, _traits.Limit, _traits.QuantizedBitsPerPixel);
            context.Update(errorValue, default(TMode).IsLossless ? 0 : _nearLossless, _traits.ResetThreshold);
            reconstructed[index] = ReconstructRegular<TMode>(correctedPrediction, ApplySign(errorValue, sign));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DecodeRegularSample(
            JpegLsGolombCodeReader reader,
            int[] samples,
            ProcessingState state,
            int x,
            int y)
        {
            GetNeighbors(samples, state, x, y, out var left, out var above, out var aboveLeft, out var aboveRight);
            ref var context = ref state.Model.GetContext(left, above, aboveLeft, aboveRight, out var sign, out var predicted);
            DecodeRegularSample<GeneralMode>(reader, samples, state, GetSampleIndex(x, y, state.Component), ref context, sign, predicted);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DecodeRegularSample<TMode>(JpegLsGolombCodeReader reader, int[] samples, ProcessingState state,
            int index, ref JpegLsRegularContextState context, int sign, int predicted) where TMode : struct, ICodingMode
        {
            var parameter = context.GetGolombParameter();
            var correctedPrediction = _traits.CorrectPrediction(predicted + ApplySign(context.C, sign));
            var mappedError = reader.DecodeMappedValue(parameter, _traits.Limit, _traits.QuantizedBitsPerPixel);
            var errorValue = UnmapErrorValue(mappedError);
            if (parameter == 0)
            {
                errorValue ^= context.GetErrorCorrection(parameter, default(TMode).IsLossless ? 0 : _nearLossless);
            }

            context.Update(errorValue, default(TMode).IsLossless ? 0 : _nearLossless, _traits.ResetThreshold);
            samples[index] = ReconstructRegular<TMode>(
                correctedPrediction,
                ApplySign(errorValue, sign));
        }

        private int EncodeRunMode(
            JpegLsGolombCodeWriter writer,
            ProcessingState state,
            int[] original,
            int[] reconstructed,
            int x,
            int y,
            int left)
        {
            var scanner = state.Scanner;
            var component = state.Component;
            var runLength = 0;
            if (_componentCount == 1 && Vector.IsHardwareAccelerated)
            {
                var index = GetSampleIndex(x, y, component);
                var remaining = _width - x;
                var value = new Vector<int>(left);
                var tolerance = new Vector<int>(_nearLossless);
                while (runLength <= remaining - Vector<int>.Count
                    && Vector.LessThanOrEqualAll(Vector.Abs(new Vector<int>(original, index + runLength) - value), tolerance))
                {
                    runLength += Vector<int>.Count;
                }
                if (_nearLossless != 0)
                {
                    reconstructed.AsSpan(index, runLength).Fill(left);
                }
            }
            while (x + runLength < _width)
            {
                var index = GetSampleIndex(x + runLength, y, component);
                if (Math.Abs(original[index] - left) > _nearLossless)
                {
                    break;
                }

                if (_nearLossless != 0) { reconstructed[index] = left; }
                runLength++;
            }

            var endOfLine = x + runLength == _width;
            scanner.EncodeRunLength(writer, runLength, endOfLine);
            if (endOfLine)
            {
                return runLength;
            }

            var interruptionX = x + runLength;
            var interruptionIndex = GetSampleIndex(interruptionX, y, component);
            var above = HasPreviousLine(state, y)
                ? reconstructed[GetSampleIndex(interruptionX, y - 1, component)]
                : 0;
            var context = Math.Abs(left - above) <= _nearLossless
                ? scanner.RunInterruptionContexts[1]
                : scanner.RunInterruptionContexts[0];
            var sign = context == scanner.RunInterruptionContexts[1] ? 1 : Sign(above - left);
            var reference = context == scanner.RunInterruptionContexts[1] ? left : above;
            var errorValue = _traits.ComputeErrorValue((original[interruptionIndex] - reference) * sign);

            scanner.EncodeRunInterruption(writer, context, errorValue);
            reconstructed[interruptionIndex] = _traits.ComputeReconstructedSample(reference, errorValue * sign);
            scanner.DecrementRunIndex();
            return runLength + 1;
        }

        private int DecodeRunMode(
            JpegLsGolombCodeReader reader,
            ProcessingState state,
            int[] samples,
            int x,
            int y,
            int left)
        {
            try
            {
                var scanner = state.Scanner;
                var component = state.Component;
                var runLength = scanner.DecodeRunLength(reader, _width - x);
                if (_componentCount == 1)
                {
                    samples.AsSpan(GetSampleIndex(x, y, component), runLength).Fill(left);
                }
                else
                {
                    for (var index = 0; index < runLength; index++)
                    {
                        samples[GetSampleIndex(x + index, y, component)] = left;
                    }
                }

                if (x + runLength >= _width)
                {
                    return runLength;
                }

                var interruptionX = x + runLength;
                var above = HasPreviousLine(state, y)
                    ? samples[GetSampleIndex(interruptionX, y - 1, component)]
                    : 0;
                var context = Math.Abs(left - above) <= _nearLossless
                    ? scanner.RunInterruptionContexts[1]
                    : scanner.RunInterruptionContexts[0];
                var sign = context == scanner.RunInterruptionContexts[1] ? 1 : Sign(above - left);
                var reference = context == scanner.RunInterruptionContexts[1] ? left : above;
                var errorValue = scanner.DecodeRunInterruption(reader, context);
                samples[GetSampleIndex(interruptionX, y, component)] = _traits.ComputeReconstructedSample(reference, errorValue * sign);
                scanner.DecrementRunIndex();
                return runLength + 1;
            }
            catch (Exception exception)
            {
                throw new DicomCodecException(
                    $"JPEG-LS run mode decode failed at component {state.Component}, x {x}, y {y}, " +
                    $"run index {state.Scanner.RunIndex}: {exception.Message}", exception);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsRunMode(int left, int above, int aboveLeft, int aboveRight, JpegLsTraits traits)
        {
            return traits.IsNear(aboveRight, above)
                && traits.IsNear(above, aboveLeft)
                && traits.IsNear(aboveLeft, left);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void GetNeighbors(int[] samples, ProcessingState state, int x, int y, out int left, out int above, out int aboveLeft, out int aboveRight)
        {
            var component = state.Component;
            var hasPreviousLine = HasPreviousLine(state, y);
            var index = (y * _width + x) * _componentCount + component;
            var aboveIndex = index - _width * _componentCount;
            if (x == 0)
            {
                left = state.PreviousLineFirstSample;
                above = hasPreviousLine ? state.PreviousLineFirstSample : 0;
                aboveLeft = state.PreviousPreviousLineFirstSample;
                aboveRight = hasPreviousLine && _width > 1
                    ? samples[GetSampleIndex(1, y - 1, component)]
                    : above;
                return;
            }

            above = hasPreviousLine ? samples[aboveIndex] : 0;
            left = samples[index - _componentCount];
            aboveLeft = hasPreviousLine ? samples[aboveIndex - _componentCount] : 0;
            aboveRight = hasPreviousLine
                ? samples[aboveIndex + (x + 1 < _width ? _componentCount : 0)]
                : above;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool HasPreviousLine(ProcessingState state, int y)
        {
            return y > state.RestartStartLine;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int GetSampleIndex(int x, int y, int component)
        {
            return (y * _width + x) * _componentCount + component;
        }

        private ProcessingState[] CreateComponentStates(int restartStartLine = 0)
        {
            var states = new ProcessingState[_componentCount];
            var sharedModel = _interleaveMode == JpegLsInterleaveMode.Line || _interleaveMode == JpegLsInterleaveMode.Sample
                ? new JpegLsContextModel(_traits)
                : null;
            var sharedRunContexts = sharedModel == null
                ? null
                : new[]
                {
                    new JpegLsRunModeContext(0, sharedModel.Traits.Range),
                    new JpegLsRunModeContext(1, sharedModel.Traits.Range),
                };
            var sharedScanner = _interleaveMode == JpegLsInterleaveMode.Sample
                ? new JpegLsRunModeScanner(sharedModel!.Traits, sharedRunContexts)
                : null;
            for (var component = 0; component < _componentCount; component++)
            {
                var model = sharedModel ?? new JpegLsContextModel(_traits);
                states[component] = new ProcessingState(
                    component,
                    0,
                    _height,
                    model,
                    sharedScanner ?? new JpegLsRunModeScanner(model.Traits, sharedRunContexts),
                    edgeState: null,
                    restartStartLine);
            }

            return states;
        }

        private ProcessingState[] CreateProcessingOrder(ProcessingState[] states)
        {
            return CreateProcessingOrder(states, 0, _height);
        }

        private ProcessingState[] CreateProcessingOrder(ProcessingState[] states, int startLine, int endLine)
        {
            if (_interleaveMode == JpegLsInterleaveMode.None || _componentCount == 1)
            {
                var order = new ProcessingState[_componentCount];
                for (var component = 0; component < _componentCount; component++)
                {
                    order[component] = states[component].ForLines(startLine, endLine);
                }

                return order;
            }

            if (_interleaveMode == JpegLsInterleaveMode.Line)
            {
                var order = new ProcessingState[(endLine - startLine) * _componentCount];
                var index = 0;
                for (var y = startLine; y < endLine; y++)
                {
                    for (var component = 0; component < _componentCount; component++)
                    {
                        order[index++] = states[component].ForLines(y, y + 1);
                    }
                }

                return order;
            }

            throw new DicomCodecException($"JPEG-LS interleave mode {_interleaveMode} is not supported.");
        }

        private bool UseLosslessMode => _nearLossless == 0 && (_maximumSampleValue & (_maximumSampleValue + 1)) == 0;

        private interface IScanOperation { bool IsEncoding { get; } }
        private readonly struct EncodeOperation : IScanOperation { public bool IsEncoding => true; }
        private readonly struct DecodeOperation : IScanOperation { public bool IsEncoding => false; }

        private interface ICodingMode { bool IsLossless { get; } }
        private readonly struct LosslessMode : ICodingMode { public bool IsLossless => true; }
        private readonly struct GeneralMode : ICodingMode { public bool IsLossless => false; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ComputeRegularError<TMode>(int error) where TMode : struct, ICodingMode
        {
            if (default(TMode).IsLossless)
            {
                var half = (_maximumSampleValue + 1) >> 1;
                return ((error + half) & _maximumSampleValue) - half;
            }
            return _traits.ComputeErrorValue(error);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ReconstructRegular<TMode>(int prediction, int error) where TMode : struct, ICodingMode
        {
            return default(TMode).IsLossless ? (prediction + error) & _maximumSampleValue
                : _traits.ComputeReconstructedSample(prediction, error);
        }

        private static int MapErrorValue(int errorValue)
        {
            return (errorValue << 1) ^ (errorValue >> 31);
        }

        private static int UnmapErrorValue(int mappedValue)
        {
            return (mappedValue >> 1) ^ -(mappedValue & 1);
        }

        private static int ApplySign(int value, int sign)
        {
            return (sign ^ value) - sign;
        }

        private static int Sign(int value)
        {
            return value < 0 ? -1 : 1;
        }

        private sealed class ProcessingState
        {
            private readonly EdgeState _edgeState;

            public ProcessingState(
                int component,
                int startLine,
                int endLine,
                JpegLsContextModel model,
                JpegLsRunModeScanner? scanner,
                EdgeState? edgeState,
                int restartStartLine)
            {
                Component = component;
                StartLine = startLine;
                EndLine = endLine;
                Model = model;
                Scanner = scanner ?? new JpegLsRunModeScanner(model.Traits);
                _edgeState = edgeState ?? new EdgeState();
                RestartStartLine = restartStartLine;
            }

            public int Component { get; }

            public int StartLine { get; }

            public int EndLine { get; }

            public JpegLsContextModel Model { get; }

            public JpegLsRunModeScanner Scanner { get; }

            public int RestartStartLine { get; }

            public int PreviousLineFirstSample
            {
                get { return _edgeState.PreviousLineFirstSample; }
            }

            public int PreviousPreviousLineFirstSample
            {
                get { return _edgeState.PreviousPreviousLineFirstSample; }
            }

            public ProcessingState ForLines(int startLine, int endLine)
            {
                return new ProcessingState(Component, startLine, endLine, Model, Scanner, _edgeState, RestartStartLine);
            }

            public void UpdateLineEdge(int firstSample)
            {
                _edgeState.PreviousPreviousLineFirstSample = _edgeState.PreviousLineFirstSample;
                _edgeState.PreviousLineFirstSample = firstSample;
            }
        }

        private sealed class EdgeState
        {
            public int PreviousLineFirstSample { get; set; }

            public int PreviousPreviousLineFirstSample { get; set; }
        }
    }
}

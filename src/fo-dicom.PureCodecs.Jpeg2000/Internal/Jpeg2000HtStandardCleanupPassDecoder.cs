using System;
using System.Buffers.Binary;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal
{
    internal static class Jpeg2000HtStandardCleanupPassDecoder
    {
        [ThreadStatic]
        private static ushort[]? _scratchBuffer;

        [ThreadStatic]
        private static uint[]? _magnitudeScratchBuffer;

        public static Jpeg2000ClassicCodeBlock Decode(byte[] cleanupPass, int width, int height, int missingMostSignificantBits)
        {
            return Decode(cleanupPass, Array.Empty<byte>(), passCount: 1, width, height, missingMostSignificantBits);
        }

        public static Jpeg2000ClassicCodeBlock Decode(byte[] cleanupPass, byte[] refinementPasses, int passCount, int width, int height, int missingMostSignificantBits)
        {
            return new Jpeg2000ClassicCodeBlock(
                width,
                height,
                DecodeCoefficients(cleanupPass, refinementPasses, passCount, width, height, missingMostSignificantBits));
        }

        public static int[] DecodeCoefficients(byte[] cleanupPass, byte[] refinementPasses, int passCount, int width, int height,
            int missingMostSignificantBits, int[]? coefficientBuffer = null)
        {
            if (cleanupPass == null)
            {
                throw new ArgumentNullException(nameof(cleanupPass));
            }

            return DecodeSegment(new ArraySegment<byte>(cleanupPass), refinementPasses, passCount, width, height,
                missingMostSignificantBits, coefficientBuffer);
        }

        internal static int[] DecodeSegment(ArraySegment<byte> cleanupPass, byte[] refinementPasses, int passCount, int width, int height,
            int missingMostSignificantBits, int[]? coefficientBuffer)
        {
            refinementPasses = refinementPasses ?? Array.Empty<byte>();
            if (width <= 0 || height <= 0)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K cleanup pass dimensions are invalid.");
            }

            if (passCount > 1 && refinementPasses.Length == 0)
            {
                passCount = 1;
            }

            if (passCount > 3)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K pure decoder currently supports up to three HT coding passes.");
            }

            if (cleanupPass.Count < 2)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K cleanup pass is too short.");
            }

            var end = cleanupPass.Offset + cleanupPass.Count;
            var data = cleanupPass.Array!;
            var scup = (data[end - 1] << 4) + (data[end - 2] & 0x0F);
            if (scup < 2 || scup > cleanupPass.Count || scup > 4079)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K cleanup pass has an invalid Scup locator.");
            }

            var p = 30 - missingMostSignificantBits;
            if (p <= 0)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K cleanup pass requires a positive CUP bit-plane.");
            }

            // Reserve the end marker after the final pair of quads, even on odd widths.
            var sstr = (((width + 3) & ~3) + 2 + 7) & ~7;
            var keepSignificance = passCount > 1;
            var scratch = RentScratch(sstr * (keepSignificance ? (height + 1) / 2 : 2));
            var sampleCount = checked(width * height);
            var coefficients = coefficientBuffer;
            if (coefficients == null || coefficients.Length < sampleCount)
            {
                coefficients = new int[sampleCount];
            }
            else
            {
                // The cleanup pass writes significant samples only.
                Array.Clear(coefficients, 0, sampleCount);
            }
            DecodeCleanupRows(data, width, height, cleanupPass.Offset, end, scup, sstr, scratch, keepSignificance,
                p, missingMostSignificantBits + 2, coefficients);
            if (passCount > 1)
            {
                DecodeRefinementPasses(refinementPasses, passCount, coefficients, width, height, p, sstr, scratch);
            }

            return coefficients;
        }

        private static ushort[] RentScratch(int length)
        {
            var scratch = _scratchBuffer;
            if (scratch == null || scratch.Length < length)
            {
                scratch = new ushort[length];
                _scratchBuffer = scratch;
                return scratch;
            }

            // Each cleanup row writes every entry it and the next row can read.
            return scratch;
        }

        private static void DecodeRefinementPasses(
            byte[] refinementPasses,
            int passCount,
            int[] coefficients,
            int width,
            int height,
            int bitPlane,
            int sstr,
            ushort[] scratch)
        {
            if (bitPlane < 2)
            {
                return;
            }

            var mstr = (((width + 3) >> 2) + 2 + 7) & ~7;
            var sigma = new ushort[mstr * (((height + 3) >> 2) + 1)];
            BuildSigmaFromCleanup(scratch, sstr, sigma, mstr, width, height);
            DecodeSignificancePropagation(refinementPasses, coefficients, sigma, mstr, width, height, bitPlane);
            if (passCount > 2)
            {
                DecodeMagnitudeRefinement(refinementPasses, coefficients, sigma, mstr, width, height, bitPlane);
            }
        }

        private static void BuildSigmaFromCleanup(ushort[] scratch, int sstr, ushort[] sigma, int mstr, int width, int height)
        {
            int y;
            for (y = 0; y < height; y += 4)
            {
                var sp = (y >> 1) * sstr;
                var dp = (y >> 2) * mstr;
                for (var x = 0; x < width; x += 4, sp += 4, dp++)
                {
                    var t0 = ((scratch[sp] & 0x30u) >> 4) | ((scratch[sp] & 0xC0u) >> 2);
                    t0 |= ((scratch[sp + 2] & 0x30u) << 4) | ((scratch[sp + 2] & 0xC0u) << 6);
                    uint t1 = 0;
                    if (y + 2 < height)
                    {
                        t1 = ((scratch[sp + sstr] & 0x30u) >> 2) | (scratch[sp + sstr] & 0xC0u);
                        t1 |= ((scratch[sp + sstr + 2] & 0x30u) << 6) | ((scratch[sp + sstr + 2] & 0xC0u) << 8);
                    }

                    sigma[dp] = (ushort)(t0 | t1);
                }

                sigma[dp] = 0;
            }

            var reset = (y >> 2) * mstr;
            for (var x = 0; x < width; x += 4, reset++)
            {
                sigma[reset] = 0;
            }

            sigma[reset] = 0;
        }

        private static void DecodeSignificancePropagation(byte[] refinementPasses, int[] coefficients, ushort[] sigma, int mstr, int width, int height, int bitPlane)
        {
            var prevRowSig = new ushort[((width + 3) >> 2) + 8];
            var reader = new HtForwardSegmentReader(refinementPasses, refinementPasses.Length, 0x00);
            for (var y = 0; y < height; y += 4)
            {
                var pattern = 0xFFFFu;
                if (height - y < 4)
                {
                    pattern = 0x7777u;
                    if (height - y < 3)
                    {
                        pattern = 0x3333u;
                        if (height - y < 2)
                        {
                            pattern = 0x1111u;
                        }
                    }
                }

                var prev = 0u;
                for (var x = 0; x < width; x += 4)
                {
                    var currentPattern = pattern;
                    var outside = x + 4 - width;
                    if (outside > 0)
                    {
                        currentPattern >>= outside * 4;
                    }

                    var sigmaIndex = (y >> 2) * mstr + (x >> 2);
                    var ps = ReadTwoUShorts(prevRowSig, x >> 2);
                    var ns = ReadTwoUShorts(sigma, sigmaIndex + mstr);
                    var u = (ps & 0x88888888u) >> 3;
                    u |= (ns & 0x11111111u) << 3;

                    var cs = ReadTwoUShorts(sigma, sigmaIndex);
                    var mbr = cs;
                    mbr |= (cs & 0x77777777u) << 1;
                    mbr |= (cs & 0xEEEEEEEEu) >> 1;
                    mbr |= u;
                    var t = mbr;
                    mbr |= t << 4;
                    mbr |= t >> 4;
                    mbr |= prev >> 12;
                    mbr &= currentPattern;
                    mbr &= ~cs;

                    var newSig = mbr;
                    if (newSig != 0)
                    {
                        var codeword = reader.Fetch();
                        var consumed = 0;
                        var colMask = 0xFu;
                        var invSig = ~cs & currentPattern;
                        for (var i = 0; i < 16; i += 4, colMask <<= 4)
                        {
                            if ((colMask & newSig) == 0)
                            {
                                continue;
                            }

                            var sampleMask = 0x1111u & colMask;
                            if ((newSig & sampleMask) != 0)
                            {
                                newSig &= ~sampleMask;
                                if ((codeword & 1) != 0)
                                {
                                    newSig |= (0x33u << i) & invSig;
                                }

                                codeword >>= 1;
                                consumed++;
                            }

                            sampleMask <<= 1;
                            if ((newSig & sampleMask) != 0)
                            {
                                newSig &= ~sampleMask;
                                if ((codeword & 1) != 0)
                                {
                                    newSig |= (0x76u << i) & invSig;
                                }

                                codeword >>= 1;
                                consumed++;
                            }

                            sampleMask <<= 1;
                            if ((newSig & sampleMask) != 0)
                            {
                                newSig &= ~sampleMask;
                                if ((codeword & 1) != 0)
                                {
                                    newSig |= (0xECu << i) & invSig;
                                }

                                codeword >>= 1;
                                consumed++;
                            }

                            sampleMask <<= 1;
                            if ((newSig & sampleMask) != 0)
                            {
                                newSig &= ~sampleMask;
                                if ((codeword & 1) != 0)
                                {
                                    newSig |= (0xC8u << i) & invSig;
                                }

                                codeword >>= 1;
                                consumed++;
                            }
                        }

                        if (newSig != 0)
                        {
                            var value = 3u << (bitPlane - 2);
                            colMask = 0xFu;
                            for (var i = 0; i < 4; i++, colMask <<= 4)
                            {
                                if ((colMask & newSig) == 0)
                                {
                                    continue;
                                }

                                var column = x + i;
                                if (column >= width)
                                {
                                    break;
                                }

                                var sampleMask = 0x1111u & colMask;
                                if ((newSig & sampleMask) != 0 && y < height)
                                {
                                    coefficients[(y * width) + column] = unchecked((int)(((codeword & 1) << 31) | value));
                                    codeword >>= 1;
                                    consumed++;
                                }

                                sampleMask <<= 1;
                                if ((newSig & sampleMask) != 0 && y + 1 < height)
                                {
                                    coefficients[((y + 1) * width) + column] = unchecked((int)(((codeword & 1) << 31) | value));
                                    codeword >>= 1;
                                    consumed++;
                                }

                                sampleMask <<= 1;
                                if ((newSig & sampleMask) != 0 && y + 2 < height)
                                {
                                    coefficients[((y + 2) * width) + column] = unchecked((int)(((codeword & 1) << 31) | value));
                                    codeword >>= 1;
                                    consumed++;
                                }

                                sampleMask <<= 1;
                                if ((newSig & sampleMask) != 0 && y + 3 < height)
                                {
                                    coefficients[((y + 3) * width) + column] = unchecked((int)(((codeword & 1) << 31) | value));
                                    codeword >>= 1;
                                    consumed++;
                                }
                            }
                        }

                        reader.Advance(consumed);
                    }

                    newSig |= cs;
                    WriteLowUShort(prevRowSig, x >> 2, newSig);
                    var integrated = newSig;
                    integrated |= (integrated & 0x7777u) << 1;
                    integrated |= (integrated & 0xEEEEu) >> 1;
                    prev = (integrated | u) & 0xF000u;
                }
            }
        }

        private static void DecodeMagnitudeRefinement(byte[] refinementPasses, int[] coefficients, ushort[] sigma, int mstr, int width, int height, int bitPlane)
        {
            var reader = new HtReverseMrpReader(refinementPasses);
            var half = 1u << (bitPlane - 2);
            for (var y = 0; y < height; y += 4)
            {
                var sigmaIndex = (y >> 2) * mstr;
                for (var x = 0; x < width; x += 8, sigmaIndex += 2)
                {
                    var codeword = reader.Fetch();
                    var sig = ReadTwoUShorts(sigma, sigmaIndex);
                    var colMask = 0xFu;
                    if (sig != 0)
                    {
                        for (var columnOffset = 0; columnOffset < 8; columnOffset++, colMask <<= 4)
                        {
                            if ((sig & colMask) == 0)
                            {
                                continue;
                            }

                            var column = x + columnOffset;
                            if (column >= width)
                            {
                                break;
                            }

                            var sampleMask = 0x11111111u & colMask;
                            for (var rowOffset = 0; rowOffset < 4; rowOffset++)
                            {
                                if ((sig & sampleMask) != 0 && y + rowOffset < height)
                                {
                                    var symbol = codeword & 1u;
                                    symbol = (1u - symbol) << (bitPlane - 1);
                                    symbol |= half;
                                    var index = ((y + rowOffset) * width) + column;
                                    coefficients[index] = unchecked((int)((uint)coefficients[index] ^ symbol));
                                    codeword >>= 1;
                                }

                                sampleMask <<= 1;
                            }
                        }
                    }

                    reader.Advance(PopCount(sig));
                }
            }
        }

        private static void DecodeCleanupRows(
            byte[] cleanupPass, int width, int height, int start, int end, int scup, int sstr, ushort[] scratch,
            bool keepSignificance, int bitPlane, int mmsbp2, int[] coefficients)
        {
            var mel = new HtMelSegmentReader(cleanupPass, end, scup);
            var vlc = new HtReverseSegmentReader(cleanupPass, end, scup);
            var magSgn = new HtForwardSegmentReader(cleanupPass, end - scup, 0xFF, start);
            // The initial row writes every active entry and the trailing neighbor.
            var magnitudeScratchLength = ((width + 1) / 2) + 1;
            var vScratch = _magnitudeScratchBuffer;
            if (vScratch == null || vScratch.Length < magnitudeScratchLength)
            {
                vScratch = _magnitudeScratchBuffer = new uint[magnitudeScratchLength];
            }
            var run = mel.GetRun();
            var context = 0u;
            var sp = 0;

            for (var x = 0; x < width; sp += 4)
            {
                var vlcValue = vlc.Fetch();
                var t0 = Jpeg2000HtStandardTables.VlcTable0[context + (vlcValue & 0x7F)];
                if (context == 0)
                {
                    run -= 2;
                    t0 = run == -1 ? t0 : (ushort)0;
                    if (run < 0)
                    {
                        run = mel.GetRun();
                    }
                }

                scratch[sp] = t0;
                x += 2;
                context = ((uint)(t0 & 0x10) << 3) | ((uint)(t0 & 0xE0) << 2);
                vlcValue = vlc.Advance(t0 & 0x7u);

                var t1 = Jpeg2000HtStandardTables.VlcTable0[context + (vlcValue & 0x7F)];
                if (context == 0 && x < width)
                {
                    run -= 2;
                    t1 = run == -1 ? t1 : (ushort)0;
                    if (run < 0)
                    {
                        run = mel.GetRun();
                    }
                }

                t1 = x < width ? t1 : (ushort)0;
                scratch[sp + 2] = t1;
                x += 2;
                context = ((uint)(t1 & 0x10) << 3) | ((uint)(t1 & 0xE0) << 2);
                vlcValue = vlc.Advance(t1 & 0x7u);

                var uvlcMode = ((uint)(t0 & 0x8) << 3) | ((uint)(t1 & 0x8) << 4);
                if (uvlcMode == 0)
                {
                    scratch[sp + 1] = 1;
                    scratch[sp + 3] = 1;
                    continue;
                }

                if (uvlcMode == 0xC0)
                {
                    run -= 2;
                    uvlcMode += run == -1 ? 0x40u : 0u;
                    if (run < 0)
                    {
                        run = mel.GetRun();
                    }
                }

                var uvlcIndex = uvlcMode + (vlcValue & 0x3F);
                var uvlcEntry = Jpeg2000HtStandardTables.UvlcTable0[uvlcIndex];
                var uvlcBias = Jpeg2000HtStandardTables.UvlcBias[uvlcIndex];
                vlcValue = vlc.Advance(uvlcEntry & 0x7u);
                uvlcEntry >>= 3;
                var suffixLength = uvlcEntry & 0xFu;
                var suffix = vlcValue & ((1u << (int)suffixLength) - 1u);
                vlcValue = vlc.Advance(suffixLength);
                uvlcEntry >>= 4;
                var quad0SuffixLength = uvlcEntry & 0x7u;
                uvlcEntry >>= 3;
                var uQ0 = (uvlcEntry & 0x7u) + (suffix & ~(0xFFu << (int)quad0SuffixLength));
                var uQ1 = (uvlcEntry >> 3) + (suffix >> (int)quad0SuffixLength);
                if (uQ0 - (uvlcBias & 0x3u) > 32)
                {
                    uQ0 += (vlcValue & 0xFu) << 2;
                    vlcValue = vlc.Advance(4);
                }

                if (uQ1 - (uvlcBias >> 2) > 32)
                {
                    uQ1 += (vlcValue & 0xFu) << 2;
                    vlc.Advance(4);
                }

                scratch[sp + 1] = (ushort)(uQ0 + 1);
                scratch[sp + 3] = (ushort)(uQ1 + 1);
            }

            scratch[sp] = 0;
            scratch[sp + 1] = 0;
            DecodeMagSgnRow(ref magSgn, coefficients, width, height, 0, scratch, vScratch, 0, bitPlane, mmsbp2, initial: true);

            var rowStart = 0;
            for (var y = 2; y < height; y += 2)
            {
                var previousRow = rowStart;
                rowStart = keepSignificance ? previousRow + sstr : sstr - previousRow;
                var previousOffset = previousRow - rowStart;
                context = 0;
                sp = rowStart;
                for (var x = 0; x < width; sp += 4)
                {
                    var above = sp + previousOffset;
                    context |= ((uint)(scratch[above] & 0xA0) << 2);
                    context |= ((uint)(scratch[above + 2] & 0x20) << 4);

                    var vlcValue = vlc.Fetch();
                    var t0 = Jpeg2000HtStandardTables.VlcTable1[context + (vlcValue & 0x7F)];
                    if (context == 0)
                    {
                        run -= 2;
                        t0 = run == -1 ? t0 : (ushort)0;
                        if (run < 0)
                        {
                            run = mel.GetRun();
                        }
                    }

                    scratch[sp] = t0;
                    x += 2;
                    context = ((uint)(t0 & 0x40) << 2) | ((uint)(t0 & 0x80) << 1);
                    context |= (uint)(scratch[above] & 0x80);
                    context |= ((uint)(scratch[above + 2] & 0xA0) << 2);
                    context |= ((uint)(scratch[above + 4] & 0x20) << 4);
                    vlcValue = vlc.Advance(t0 & 0x7u);

                    var t1 = Jpeg2000HtStandardTables.VlcTable1[context + (vlcValue & 0x7F)];
                    if (context == 0 && x < width)
                    {
                        run -= 2;
                        t1 = run == -1 ? t1 : (ushort)0;
                        if (run < 0)
                        {
                            run = mel.GetRun();
                        }
                    }

                    t1 = x < width ? t1 : (ushort)0;
                    scratch[sp + 2] = t1;
                    x += 2;
                    context = ((uint)(t1 & 0x40) << 2) | ((uint)(t1 & 0x80) << 1);
                    context |= (uint)(scratch[above + 2] & 0x80);
                    vlcValue = vlc.Advance(t1 & 0x7u);

                    var uvlcMode = ((uint)(t0 & 0x8) << 3) | ((uint)(t1 & 0x8) << 4);
                    if (uvlcMode == 0)
                    {
                        scratch[sp + 1] = 0;
                        scratch[sp + 3] = 0;
                        continue;
                    }

                    var uvlcEntry = Jpeg2000HtStandardTables.UvlcTable1[uvlcMode + (vlcValue & 0x3F)];
                    vlcValue = vlc.Advance(uvlcEntry & 0x7u);
                    uvlcEntry >>= 3;
                    var suffixLength = uvlcEntry & 0xFu;
                    var suffix = vlcValue & ((1u << (int)suffixLength) - 1u);
                    vlc.Advance(suffixLength);
                    uvlcEntry >>= 4;
                    var quad0SuffixLength = uvlcEntry & 0x7u;
                    uvlcEntry >>= 3;
                    var uQ0 = (uvlcEntry & 0x7u) + (suffix & ~(0xFFu << (int)quad0SuffixLength));
                    var uQ1 = (uvlcEntry >> 3) + (suffix >> (int)quad0SuffixLength);
                    if (uQ0 > 32)
                    {
                        uQ0 += (vlcValue & 0xFu) << 2;
                        vlcValue = vlc.Advance(4);
                    }

                    if (uQ1 > 32)
                    {
                        uQ1 += (vlcValue & 0xFu) << 2;
                        vlc.Advance(4);
                    }

                    scratch[sp + 1] = (ushort)uQ0;
                    scratch[sp + 3] = (ushort)uQ1;
                }

                scratch[sp] = 0;
                scratch[sp + 1] = 0;
                DecodeMagSgnRow(ref magSgn, coefficients, width, height, rowStart, scratch, vScratch, y, bitPlane, mmsbp2, initial: false);
            }
        }

        private static void DecodeMagSgnRow(
            ref HtForwardSegmentReader reader,
            int[] coefficients,
            int width,
            int height,
            int sp,
            ushort[] scratch,
            uint[] vScratch,
            int y,
            int bitPlane,
            int mmsbp2,
            bool initial)
        {
            var dp = y * width;
            var prevVn = 0u;
            var vp = 0;
            var hasBottom = y + 1 < height;
            for (var x = 0; x < width; sp += 2, vp++)
            {
                var inf = scratch[sp];
                var uq = scratch[sp + 1];
                var u = initial ? uq : uq + Kappa(inf, vScratch[vp], vScratch[vp + 1]);
                if (u > mmsbp2)
                {
                    throw Jpeg2000Binary.CreateException($"HTJ2K cleanup pass has an invalid U value. U={u}, max={mmsbp2}, x={x}, y={y}, inf=0x{inf:X4}, uq={uq}.");
                }

                if ((inf & 0xF0) == 0)
                {
                    vScratch[vp] = prevVn;
                    prevVn = 0;
                    dp += 2;
                    x += 2;
                    continue;
                }

                if (u >= 1 && u <= Jpeg2000HtMagSgnLengths.MaxQuadU && hasBottom && x + 1 < width)
                {
                    var lengths = Jpeg2000HtMagSgnLengths.Packed[(u << 8) | (inf & 0xF0) | (inf >> 12)];
                    var n0 = lengths & 31;
                    var n1 = (lengths >> 5) & 31;
                    var n2 = (lengths >> 10) & 31;
                    var n3 = (lengths >> 15) & 31;
                    var count = lengths >> 20;
                    // With U=1 an embedded sample can take its sign from beyond the quad.
                    var bits = count <= 32 ? reader.ReadBits(count, u == 1 ? 1 : 0) : reader.ReadWideBits(count);
                    var mask0 = -((inf >> 4) & 1);
                    var mask1 = -((inf >> 5) & 1);
                    var mask2 = -((inf >> 6) & 1);
                    var mask3 = -((inf >> 7) & 1);
                    coefficients[dp] = DecodeMagnitude((uint)bits, n0, inf, bitPlane, out _) & mask0;
                    coefficients[dp + width] = DecodeMagnitude((uint)(bits >> n0), n1, inf >> 1, bitPlane, out var leftVn) & mask1;
                    coefficients[dp + 1] = DecodeMagnitude((uint)(bits >> (n0 + n1)), n2, inf >> 2, bitPlane, out _) & mask2;
                    coefficients[dp + width + 1] = DecodeMagnitude((uint)(bits >> (n0 + n1 + n2)), n3, inf >> 3, bitPlane, out var rightVn) & mask3;
                    vScratch[vp] = prevVn | (leftVn & (uint)mask1);
                    prevVn = rightVn & (uint)mask3;
                    dp += 2;
                    x += 2;
                    continue;
                }

                DecodeSample(ref reader, coefficients, dp, inf, u, bit: 0, bitPlane, out _);
                uint vn;
                if (hasBottom)
                {
                    DecodeSample(ref reader, coefficients, dp + width, inf, u, bit: 1, bitPlane, out vn);
                }
                else
                {
                    vn = 0;
                }

                vScratch[vp] = prevVn | vn;
                prevVn = 0;
                dp++;
                if (++x >= width)
                {
                    vp++;
                    vScratch[vp] = 0;
                    break;
                }

                DecodeSample(ref reader, coefficients, dp, inf, u, bit: 2, bitPlane, out _);
                if (hasBottom)
                {
                    DecodeSample(ref reader, coefficients, dp + width, inf, u, bit: 3, bitPlane, out prevVn);
                }
                else
                {
                    prevVn = 0;
                }

                dp++;
                x++;
            }

            vScratch[Math.Min(vp, vScratch.Length - 1)] = prevVn;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static int Kappa(int inf, uint currentVn, uint nextVn)
        {
            var gamma = inf & 0xF0;
            gamma &= gamma - 0x10;
            if (gamma == 0)
            {
                return 1;
            }

            // The low bit guard makes the combined value nonzero and the minimum exponent one.
            return (int)(BitConverter.DoubleToInt64Bits(currentVn | nextVn | 2u) >> 52) - 1023;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void DecodeSample(ref HtForwardSegmentReader reader, int[] coefficients, int index, int inf, int uq, int bit, int bitPlane, out uint vn)
        {
            if ((inf & (1 << (4 + bit))) == 0)
            {
                vn = 0;
                return;
            }

            inf >>= bit;
            var mn = uq - ((inf >> 12) & 1);
            coefficients[index] = DecodeMagnitude(reader.ReadBits(mn), mn, inf, bitPlane, out vn);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static int DecodeMagnitude(uint magSgn, int mn, int inf, int bitPlane, out uint vn)
        {
            // The validated U is at most 31 when the cleanup bit-plane is positive.
            vn = magSgn & ((1u << mn) - 1u);
            vn |= (uint)((inf >> 8) & 1) << mn;
            vn |= 1u;
            var magnitude = (vn + 2u) << (bitPlane - 1);
            return unchecked((int)((magSgn << 31) | magnitude));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static uint ReadTwoUShorts(ushort[] data, int index)
        {
            return (uint)(data[index] | (data[index + 1] << 16));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void WriteLowUShort(ushort[] data, int index, uint value)
        {
            if (index >= 0 && index < data.Length)
            {
                data[index] = (ushort)value;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static int PopCount(uint value)
        {
            value -= (value >> 1) & 0x55555555u;
            value = (value & 0x33333333u) + ((value >> 2) & 0x33333333u);
            value = (value + (value >> 4)) & 0x0F0F0F0Fu;
            return unchecked((int)((value * 0x01010101u) >> 24));
        }

        private struct HtMelSegmentReader
        {
            private static readonly int[] MelExponents = { 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5 };

            private readonly byte[] _data;
            private int _offset;
            private ulong _tmp;
            private int _bits;
            private int _size;
            private bool _unstuff;
            private int _k;
            private int _numRuns;
            private ulong _runs;

            public HtMelSegmentReader(byte[] data, int end, int scup)
            {
                _data = data;
                _offset = end - scup;
                _size = scup - 1;
                var num = Math.Min(4, _size + 1);
                for (var i = 0; i < num; i++)
                {
                    var d = _size > 0 ? _data[_offset] : 0xFF;
                    if (_size == 1)
                    {
                        d |= 0x0F;
                    }

                    if (_size > 0)
                    {
                        _offset++;
                        _size--;
                    }

                    var dBits = 8 - (_unstuff ? 1 : 0);
                    _tmp = (_tmp << dBits) | (uint)d;
                    _bits += dBits;
                    _unstuff = (d & 0xFF) == 0xFF;
                }

                _tmp <<= 64 - _bits;
            }

            public int GetRun()
            {
                if (_numRuns == 0)
                {
                    Decode();
                }

                var run = (int)(_runs & 0x7F);
                _runs >>= 7;
                _numRuns--;
                return run;
            }

            private void Decode()
            {
                if (_bits < 6)
                {
                    Read();
                }

                while (_bits >= 6 && _numRuns < 8)
                {
                    var exponent = MelExponents[_k];
                    int run;
                    if ((_tmp & (1ul << 63)) != 0)
                    {
                        run = (1 << exponent) - 1;
                        _k = Math.Min(12, _k + 1);
                        _tmp <<= 1;
                        _bits--;
                        run <<= 1;
                    }
                    else
                    {
                        run = (int)((_tmp >> (63 - exponent)) & (uint)((1 << exponent) - 1));
                        _k = Math.Max(0, _k - 1);
                        _tmp <<= exponent + 1;
                        _bits -= exponent + 1;
                        run = (run << 1) + 1;
                    }

                    var shift = _numRuns * 7;
                    _runs &= ~(0x3Ful << shift);
                    _runs |= (ulong)run << shift;
                    _numRuns++;
                }
            }

            private void Read()
            {
                if (_bits > 32)
                {
                    return;
                }

                uint value = 0xFFFFFFFF;
                if (_size > 4)
                {
                    value = ReadLittleEndian32(_data, _offset);
                    _offset += 4;
                    _size -= 4;
                }
                else if (_size > 0)
                {
                    var shift = 0;
                    while (_size > 1)
                    {
                        value = (value & ~(0xFFu << shift)) | ((uint)_data[_offset++] << shift);
                        _size--;
                        shift += 8;
                    }

                    var v = (uint)(_data[_offset++] | 0x0F);
                    value = (value & ~(0xFFu << shift)) | (v << shift);
                    _size--;
                }

                var bits = 32 - (_unstuff ? 1 : 0);
                var t = value & 0xFF;
                var unstuff = (value & 0xFF) == 0xFF;
                bits -= unstuff ? 1 : 0;
                t <<= 8 - (unstuff ? 1 : 0);
                t |= (value >> 8) & 0xFF;
                unstuff = ((value >> 8) & 0xFF) == 0xFF;
                bits -= unstuff ? 1 : 0;
                t <<= 8 - (unstuff ? 1 : 0);
                t |= (value >> 16) & 0xFF;
                unstuff = ((value >> 16) & 0xFF) == 0xFF;
                bits -= unstuff ? 1 : 0;
                t <<= 8 - (unstuff ? 1 : 0);
                t |= (value >> 24) & 0xFF;
                _unstuff = ((value >> 24) & 0xFF) == 0xFF;

                _tmp |= (ulong)t << (64 - bits - _bits);
                _bits += bits;
            }
        }

        private struct HtReverseSegmentReader
        {
            private readonly byte[] _data;
            private int _offset;
            private ulong _tmp;
            private int _bits;
            private int _size;
            private bool _unstuff;

            public HtReverseSegmentReader(byte[] data, int end, int scup)
            {
                _data = data;
                _offset = end - 2;
                _size = scup - 2;
                var d = _data[_offset--];
                _tmp = (uint)d >> 4;
                _bits = 4 - (((_tmp & 7) == 7) ? 1 : 0);
                _unstuff = (d | 0x0F) > 0x8F;
                Read();
            }

            public uint Fetch()
            {
                if (_bits < 32)
                {
                    Read();
                    if (_bits < 32)
                    {
                        Read();
                    }
                }

                return (uint)_tmp;
            }

            public uint Advance(uint bits)
            {
                _tmp >>= (int)bits;
                _bits -= (int)bits;
                return (uint)_tmp;
            }

            private void Read()
            {
                if (_bits > 32)
                {
                    return;
                }

                uint value = 0;
                if (_size > 3)
                {
                    value = ReadLittleEndian32(_data, _offset - 3);
                    _offset -= 4;
                    _size -= 4;
                }
                else if (_size > 0)
                {
                    var shift = 24;
                    while (_size > 0)
                    {
                        value |= (uint)_data[_offset--] << shift;
                        _size--;
                        shift -= 8;
                    }
                }

                // Neither 0x7F nor 0xFF can be stuffed in this word when these bits differ.
                var invertedLowBits = ~value & 0x7F7F7F7Fu;
                if ((unchecked(invertedLowBits - 0x01010101u) & ~invertedLowBits & 0x80808080u) == 0)
                {
                    var reversed = BinaryPrimitives.ReverseEndianness(value);
                    _tmp |= (ulong)reversed << _bits;
                    _bits += 32;
                    _unstuff = (value & 0xFF) > 0x8F;
                    return;
                }

                var tmp = value >> 24;
                var bits = 8 - ((_unstuff && ((value >> 24) & 0x7F) == 0x7F) ? 1 : 0);
                var unstuff = (value >> 24) > 0x8F;
                tmp |= ((value >> 16) & 0xFF) << bits;
                bits += 8 - ((unstuff && ((value >> 16) & 0x7F) == 0x7F) ? 1 : 0);
                unstuff = ((value >> 16) & 0xFF) > 0x8F;
                tmp |= ((value >> 8) & 0xFF) << bits;
                bits += 8 - ((unstuff && ((value >> 8) & 0x7F) == 0x7F) ? 1 : 0);
                unstuff = ((value >> 8) & 0xFF) > 0x8F;
                tmp |= (value & 0xFF) << bits;
                bits += 8 - ((unstuff && (value & 0x7F) == 0x7F) ? 1 : 0);
                _unstuff = (value & 0xFF) > 0x8F;
                _tmp |= (ulong)tmp << _bits;
                _bits += bits;
            }
        }

        private struct HtForwardSegmentReader
        {
            private readonly byte[] _data;
            private int _offset;
            private readonly int _end;
            private readonly byte _unstuffLimit;
            private readonly uint _unstuffMask;
            private ulong _tmp;
            private int _bits;
            private int _lastByte = -1;

            public HtForwardSegmentReader(byte[] data, int end, byte unstuffLimit, int start = 0)
            {
                _data = data;
                _offset = start;
                _end = end;
                _unstuffLimit = unstuffLimit;
                _unstuffMask = unstuffLimit * 0x01010101u;
                for (var i = 0; i < 4; i++)
                {
                    ReadByte();
                }

                ReadWord();
            }

            public uint Fetch()
            {
                while (_bits < 32)
                {
                    ReadWord();
                }

                return (uint)_tmp;
            }

            public void Advance(int bits)
            {
                _tmp >>= bits;
                _bits -= bits;
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public uint ReadBits(int bits, int lookahead = 0)
            {
                // Even a zero-length sample obtains its sign from the next bit.
                while (_bits < Math.Max(1, bits + lookahead))
                {
                    ReadWord();
                }

                var value = (uint)_tmp;
                Advance(bits);
                return value;
            }

            public ulong ReadWideBits(int bits)
            {
                if (_bits < bits)
                {
                    var missing = bits - _bits;
                    var byteCount = missing <= 32 ? 4 : 8;
                    if (_lastByte != _unstuffLimit && _offset <= _end - byteCount)
                    {
                        var source = _data.AsSpan(_offset, byteCount);
                        var word = byteCount == 4
                            ? BinaryPrimitives.ReadUInt32LittleEndian(source)
                            : BinaryPrimitives.ReadUInt64LittleEndian(source);
                        var match = word ^ (_unstuffMask | ((ulong)_unstuffMask << 32));
                        var stuffingMask = byteCount == 4 ? 0x00808080UL : 0x0080808080808080UL;
                        if ((unchecked(match - 0x0101010101010101UL) & ~match & stuffingMask) == 0)
                        {
                            // Keep the unused high bits of the new word even when the
                            // combined value would exceed the size of the reservoir.
                            var wideValue = _tmp | (word << _bits);
                            var wordBits = byteCount * 8;
                            _tmp = missing == wordBits ? 0 : word >> missing;
                            _bits = wordBits - missing;
                            _offset += byteCount;
                            _lastByte = (byte)(word >> (wordBits - 8));
                            return wideValue;
                        }
                    }

                    // Drain the reservoir before refilling across its capacity boundary.
                    var low = ReadBits(32);
                    return low | ((ulong)ReadBits(bits - 32) << 32);
                }

                var value = _tmp;
                _tmp = bits == 64 ? 0 : _tmp >> bits;
                _bits -= bits;
                return value;
            }

            private void ReadByte()
            {
                var value = _offset < _end ? _data[_offset++] : _unstuffLimit;
                var bits = _lastByte == _unstuffLimit ? 7 : 8;
                _tmp |= (ulong)(value & ((1 << bits) - 1)) << _bits;
                _bits += bits;
                _lastByte = value;
            }

            private void ReadWord()
            {
                if (_bits > 32)
                {
                    return;
                }

                if (_lastByte != _unstuffLimit && _offset <= _end - 4)
                {
                    var word = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_offset, 4));
                    var match = word ^ _unstuffMask;
                    // Only the first three bytes can cause stuffing inside this word.
                    if ((unchecked(match - 0x01010101u) & ~match & 0x00808080u) == 0)
                    {
                        _tmp |= (ulong)word << _bits;
                        _bits += 32;
                        _offset += 4;
                        _lastByte = (int)(word >> 24);
                        return;
                    }
                }

                for (var i = 0; i < 4; i++)
                {
                    ReadByte();
                }
            }
        }

        private sealed class HtReverseMrpReader
        {
            private readonly byte[] _data;
            private int _offset;
            private int _size;
            private ulong _tmp;
            private int _bits;
            private bool _unstuff;

            public HtReverseMrpReader(byte[] data)
            {
                _data = data ?? Array.Empty<byte>();
                _offset = _data.Length - 1;
                _size = _data.Length;
                _unstuff = true;
                var num = Math.Min(4, _size);
                for (var i = 0; i < num; i++)
                {
                    var d = _size-- > 0 ? _data[_offset--] : 0;
                    var bits = 8 - ((_unstuff && (d & 0x7F) == 0x7F) ? 1 : 0);
                    _tmp |= (ulong)d << _bits;
                    _bits += bits;
                    _unstuff = d > 0x8F;
                }

                Read();
            }

            public uint Fetch()
            {
                if (_bits < 32)
                {
                    Read();
                    if (_bits < 32)
                    {
                        Read();
                    }
                }

                return (uint)_tmp;
            }

            public void Advance(int bits)
            {
                _tmp >>= bits;
                _bits -= bits;
            }

            private void Read()
            {
                if (_bits > 32)
                {
                    return;
                }

                uint value = 0;
                if (_size > 3)
                {
                    value = ReadLittleEndian32(_data, _offset - 3);
                    _offset -= 4;
                    _size -= 4;
                }
                else if (_size > 0)
                {
                    var shift = 24;
                    while (_size > 0)
                    {
                        value |= (uint)_data[_offset--] << shift;
                        _size--;
                        shift -= 8;
                    }
                }

                var tmp = value >> 24;
                var bits = 8 - ((_unstuff && ((value >> 24) & 0x7F) == 0x7F) ? 1 : 0);
                var unstuff = (value >> 24) > 0x8F;
                tmp |= ((value >> 16) & 0xFF) << bits;
                bits += 8 - ((unstuff && ((value >> 16) & 0x7F) == 0x7F) ? 1 : 0);
                unstuff = ((value >> 16) & 0xFF) > 0x8F;
                tmp |= ((value >> 8) & 0xFF) << bits;
                bits += 8 - ((unstuff && ((value >> 8) & 0x7F) == 0x7F) ? 1 : 0);
                unstuff = ((value >> 8) & 0xFF) > 0x8F;
                tmp |= (value & 0xFF) << bits;
                bits += 8 - ((unstuff && (value & 0x7F) == 0x7F) ? 1 : 0);
                _unstuff = (value & 0xFF) > 0x8F;
                _tmp |= (ulong)tmp << _bits;
                _bits += bits;
            }
        }

        private static uint ReadLittleEndian32(byte[] data, int offset)
        {
            return (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
        }

    }
}

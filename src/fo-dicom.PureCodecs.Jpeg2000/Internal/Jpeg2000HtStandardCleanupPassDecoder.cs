using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal
{
    internal static class Jpeg2000HtStandardCleanupPassDecoder
    {
        [ThreadStatic]
        private static ushort[]? _scratchBuffer;

        [ThreadStatic]
        private static uint[]? _magnitudeScratchBuffer;

        private const int MaxPackedMagnitudeU = 14;
        private static readonly ushort[] InitialShortUvlc = BuildShortUvlc(Jpeg2000HtStandardTables.UvlcTable0);
        private static readonly ushort[] NonInitialShortUvlc = BuildShortUvlc(Jpeg2000HtStandardTables.UvlcTable1);
        private const ulong LaneLowBits = 0x0001000100010001ul;
        private static readonly (ushort[] Offsets, PackedMagnitudeQuad[] Quads) PackedMagnitudes = CreatePackedMagnitudes();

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
            int missingMostSignificantBits, int[]? coefficientBuffer, bool preferWideRefill = false)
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
                p, missingMostSignificantBits + 2, coefficients, preferWideRefill);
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
            bool keepSignificance, int bitPlane, int mmsbp2, int[] coefficients, bool preferWideRefill)
        {
            var mel = new HtMelSegmentReader(cleanupPass, end, scup);
            var vlc = new HtReverseSegmentReader(cleanupPass, end, scup);
            var magSgn = new HtForwardSegmentReader(cleanupPass, end - scup, 0xFF, start, preferWideRefill);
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

                var shortEntry = InitialShortUvlc[(uvlcMode << 2) | (vlcValue & 0xFF)];
                if (shortEntry != 0)
                {
                    vlc.Advance((uint)(shortEntry >> 10));
                    scratch[sp + 1] = (ushort)((shortEntry & 31) + 1);
                    scratch[sp + 3] = (ushort)(((shortEntry >> 5) & 31) + 1);
                    continue;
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

                    var shortEntry = NonInitialShortUvlc[(uvlcMode << 2) | (vlcValue & 0xFF)];
                    if (shortEntry != 0)
                    {
                        vlc.Advance((uint)(shortEntry >> 10));
                        scratch[sp + 1] = (ushort)((shortEntry & 31));
                        scratch[sp + 3] = (ushort)(((shortEntry >> 5) & 31));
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

        private static ushort[] BuildShortUvlc(ushort[] prefixes)
        {
            // Index by mode and eight bits of lookahead. Zero selects the full decoder.
            var entries = new ushort[prefixes.Length * 4];
            for (var index = 256; index < entries.Length; index++)
            {
                var bits = index & 0xFF;
                var prefix = prefixes[((index >> 8) << 6) | (bits & 0x3F)];
                var prefixLength = prefix & 7;
                var suffixLength = (prefix >> 3) & 15;
                var totalLength = prefixLength + suffixLength;
                if (totalLength == 0 || totalLength > 8)
                {
                    continue;
                }

                var suffix = (bits >> prefixLength) & ((1 << suffixLength) - 1);
                var split = (prefix >> 7) & 7;
                var left = ((prefix >> 10) & 7) + (suffix & ((1 << split) - 1));
                var right = (prefix >> 13) + (suffix >> split);
                // Larger values can use the extension bits handled by the full decoder.
                if (left < 32 && right < 32)
                {
                    entries[index] = (ushort)((totalLength << 10) | (right << 5) | left);
                }
            }

            return entries;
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
            var hasBottom = y + 1 < height;
            var packedWidth = hasBottom ? width & ~1 : 0;
            var packedLimit = (uint)Math.Max(0, Math.Min(mmsbp2, MaxPackedMagnitudeU));
            var rowStart = y * width;
            var quadCount = (width + 1) >> 1;
            var shift = bitPlane - 1;
            var coefficientMask = (uint.MaxValue >> shift) & ushort.MaxValue;
            var pairMask = ((ulong)coefficientMask << 32) | coefficientMask;
            // Validate the active rows and the trailing magnitude neighbor once.
            ref var output = ref MemoryMarshal.GetReference(coefficients.AsSpan(rowStart, hasBottom ? width * 2 : width));
            ref var row = ref MemoryMarshal.GetReference(scratch.AsSpan(sp, quadCount * 2));
            ref var magnitudes = ref MemoryMarshal.GetReference(vScratch.AsSpan(0, quadCount + 1));
            var prevVn = 0u;
            for (int x = 0, entry = 0, vp = 0; x < width; x += 2, entry += 2, vp++)
            {
                var inf = Unsafe.Add(ref row, entry);
                var uq = Unsafe.Add(ref row, entry + 1);
                ref var magnitude = ref Unsafe.Add(ref magnitudes, vp);
                var u = initial ? uq : uq + Kappa(inf, magnitude, Unsafe.Add(ref magnitude, 1));
                if ((inf & 0xF0) == 0)
                {
                    ValidateMagnitudeLength(u, mmsbp2, x, y, inf, uq);
                    magnitude = prevVn;
                    prevVn = 0;
                    continue;
                }

                if ((uint)(u - 1) < packedLimit && x < packedWidth)
                {
                    var offset = PackedMagnitudes.Offsets[inf >> 4];
                    ref readonly var quad = ref PackedMagnitudes.Quads[offset + u - 1];
                    var positions = quad.Positions;
                    var count = (positions >> 18) & 63;
                    var bits = count <= 32 ? reader.ReadPackedBits(count, positions >> 24) : reader.ReadWideBits(count);
                    var packed = (ushort)bits |
                        ((ulong)(ushort)(bits >> (positions & 63)) << 16) |
                        ((ulong)(ushort)(bits >> ((positions >> 6) & 63)) << 32) |
                        (bits >> ((positions >> 12) & 63) << 48);
                    var significant = quad.MagnitudeBase & LaneLowBits;
                    var signs = packed & significant;
                    var packedVn = (packed & quad.MagnitudeMask) | quad.MagnitudeBase;
                    // The U limit leaves enough room for +2 without a carry into the next lane.
                    var values = packedVn + (significant << 1);
                    ref var top = ref Unsafe.Add(ref output, x);
                    ref var bottom = ref Unsafe.Add(ref top, width);
                    if (BitConverter.IsLittleEndian)
                    {
                        // Each 32-bit coefficient wraps independently when shifted.
                        const ulong pairSigns = 0x0000000100000001ul;
                        var topPair = ((values & pairMask) << shift) | ((signs & pairSigns) << 31);
                        var bottomPair = (((values >> 16) & pairMask) << shift) | (((signs >> 16) & pairSigns) << 31);
                        Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref top), topPair);
                        Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref bottom), bottomPair);
                    }
                    else
                    {
                        top = unchecked((int)(((uint)(ushort)values << shift) | ((uint)signs << 31)));
                        bottom = unchecked((int)(((uint)(ushort)(values >> 16) << shift) | ((uint)(signs >> 16) << 31)));
                        Unsafe.Add(ref top, 1) = unchecked((int)(((uint)(ushort)(values >> 32) << shift) | ((uint)(signs >> 32) << 31)));
                        Unsafe.Add(ref bottom, 1) = unchecked((int)(((uint)(values >> 48) << shift) | ((uint)(signs >> 48) << 31)));
                    }
                    magnitude = prevVn | (ushort)(packedVn >> 16);
                    prevVn = (uint)(packedVn >> 48);
                    continue;
                }

                ValidateMagnitudeLength(u, mmsbp2, x, y, inf, uq);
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
                    ref var top = ref Unsafe.Add(ref output, x);
                    ref var bottom = ref Unsafe.Add(ref top, width);
                    top = DecodeMagnitude((uint)bits, n0, inf, bitPlane, out _) & mask0;
                    bottom = DecodeMagnitude((uint)(bits >> n0), n1, inf >> 1, bitPlane, out var leftVn) & mask1;
                    Unsafe.Add(ref top, 1) = DecodeMagnitude((uint)(bits >> (n0 + n1)), n2, inf >> 2, bitPlane, out _) & mask2;
                    Unsafe.Add(ref bottom, 1) = DecodeMagnitude((uint)(bits >> (n0 + n1 + n2)), n3, inf >> 3, bitPlane, out var rightVn) & mask3;
                    magnitude = prevVn | (leftVn & (uint)mask1);
                    prevVn = rightVn & (uint)mask3;
                    continue;
                }

                var dp = rowStart + x;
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

                magnitude = prevVn | vn;
                prevVn = 0;
                if (x + 1 == width)
                {
                    break;
                }

                DecodeSample(ref reader, coefficients, dp + 1, inf, u, bit: 2, bitPlane, out _);
                if (hasBottom)
                {
                    DecodeSample(ref reader, coefficients, dp + width + 1, inf, u, bit: 3, bitPlane, out prevVn);
                }
            }

            Unsafe.Add(ref magnitudes, quadCount) = prevVn;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ValidateMagnitudeLength(int u, int maximum, int x, int y, int info, int uq)
        {
            if (u > maximum)
            {
                throw Jpeg2000Binary.CreateException($"HTJ2K cleanup pass has an invalid U value. U={u}, max={maximum}, x={x}, y={y}, inf=0x{info:X4}, uq={uq}.");
            }
        }

        private static (ushort[], PackedMagnitudeQuad[]) CreatePackedMagnitudes()
        {
            // Include the significant lanes and E_1 bits in the magnitude base. Only
            // symbols produced by the VLC tables need descriptors.
            var offsets = new ushort[1 << 12];
            var used = new bool[offsets.Length];
            foreach (var info in Jpeg2000HtStandardTables.VlcTable0)
            {
                used[info >> 4] = true;
            }

            foreach (var info in Jpeg2000HtStandardTables.VlcTable1)
            {
                used[info >> 4] = true;
            }

            var count = 0;
            for (var symbol = 0; symbol < used.Length; symbol++)
            {
                if (used[symbol])
                {
                    offsets[symbol] = checked((ushort)count);
                    count += MaxPackedMagnitudeU;
                }
            }

            var quads = new PackedMagnitudeQuad[count];
            for (var symbol = 0; symbol < used.Length; symbol++)
            {
                if (used[symbol])
                {
                    BuildPackedSymbol(quads, offsets[symbol], symbol);
                }
            }

            return (offsets, quads);
        }

        private static void BuildPackedSymbol(PackedMagnitudeQuad[] quads, int index, int symbol)
        {
            var significance = symbol & 15;
            var embeddedBits = (symbol >> 4) & 15;
            var embeddings = symbol >> 8;
            for (var u = 1; u <= MaxPackedMagnitudeU; u++)
            {
                var lengths = Jpeg2000HtMagSgnLengths.Packed[(u << 8) | (significance << 4) | embeddings];
                var offset = 0;
                var positions = 0;
                var mask = 0ul;
                var magnitudeBase = 0ul;
                for (var sample = 0; sample < 4; sample++)
                {
                    var length = (lengths >> (sample * 5)) & 31;
                    offset += length;
                    positions |= offset << (sample * 6);
                    if ((significance & (1 << sample)) != 0)
                    {
                        var embedded = (ulong)((embeddedBits >> sample) & 1);
                        mask |= ((1ul << length) - 1) << (sample * 16);
                        magnitudeBase |= ((embedded << length) | 1ul) << (sample * 16);
                    }
                }

                // With U=1, the sign of an embedded sample can follow the final field.
                var required = Math.Max(1, offset + (u == 1 ? 1 : 0));
                // The low 24 bits already hold the field offsets and the consumed length.
                quads[index + u - 1] = new PackedMagnitudeQuad(positions | (required << 24), mask, magnitudeBase);
            }
        }

        private readonly struct PackedMagnitudeQuad
        {
            internal readonly int Positions;
            internal readonly ulong MagnitudeMask;
            internal readonly ulong MagnitudeBase;

            internal PackedMagnitudeQuad(int positions, ulong magnitudeMask, ulong magnitudeBase)
            {
                Positions = positions;
                MagnitudeMask = magnitudeMask;
                MagnitudeBase = magnitudeBase;
            }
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

        [MethodImpl(MethodImplOptions.NoInlining)]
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
            private readonly ulong _unstuffMask;
            private readonly int _wideRefillThreshold;
            private ulong _tmp;
            private int _bits;
            private int _lastByte = -1;

            public HtForwardSegmentReader(byte[] data, int end, byte unstuffLimit, int start = 0, bool preferWideRefill = false)
            {
                _data = data;
                _offset = start;
                _end = end;
                _unstuffLimit = unstuffLimit;
                _unstuffMask = unstuffLimit * 0x0101010101010101UL;
                // A six-byte refill needs at least 48 free bits in the reservoir.
                _wideRefillThreshold = preferWideRefill ? 16 : -1;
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

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public uint ReadPackedBits(int bits, int required)
            {
                // This path needs at most 32 bits. Each refill adds at least 28 bits.
                if (_bits < required)
                {
                    ReadWord();
                    if (_bits < required)
                    {
                        ReadWord();
                    }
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
                        var match = word ^ _unstuffMask;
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
                    uint word;
                    if (_bits <= _wideRefillThreshold && _offset <= _end - 8)
                    {
                        var wide = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_offset, 8));
                        var matches = wide ^ _unstuffMask;
                        // Append six bytes. Only the first five can cause stuffing within them.
                        if ((unchecked(matches - 0x0101010101010101UL) & ~matches & 0x0000008080808080UL) == 0)
                        {
                            _tmp |= (wide & 0x0000FFFFFFFFFFFFUL) << _bits;
                            _bits += 48;
                            _offset += 6;
                            _lastByte = (byte)(wide >> 40);
                            return;
                        }

                        word = (uint)wide;
                    }
                    else
                    {
                        word = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_offset, 4));
                    }

                    var match = word ^ (uint)_unstuffMask;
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

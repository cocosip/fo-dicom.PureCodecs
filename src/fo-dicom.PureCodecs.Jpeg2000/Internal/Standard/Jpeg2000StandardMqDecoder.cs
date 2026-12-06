namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal sealed class Jpeg2000StandardMqDecoder
    {
        private static readonly uint[] Qe =
        {
            0x5601, 0x3401, 0x1801, 0x0AC1, 0x0521, 0x0221, 0x5601, 0x5401,
            0x4801, 0x3801, 0x3001, 0x2401, 0x1C01, 0x1601, 0x5601, 0x5401,
            0x5101, 0x4801, 0x3801, 0x3401, 0x3001, 0x2801, 0x2401, 0x2201,
            0x1C01, 0x1801, 0x1601, 0x1401, 0x1201, 0x1101, 0x0AC1, 0x09C1,
            0x08A1, 0x0521, 0x0441, 0x02A1, 0x0221, 0x0141, 0x0111, 0x0085,
            0x0049, 0x0025, 0x0015, 0x0009, 0x0005, 0x0001, 0x5601
        };

        private static readonly byte[] Nmps =
        {
            1, 2, 3, 4, 5, 38, 7, 8, 9, 10, 11, 12, 13, 29, 15, 16,
            17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
            33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 45, 46
        };

        private static readonly byte[] Nlps =
        {
            1, 6, 9, 12, 29, 33, 6, 14, 14, 14, 17, 18, 20, 21, 14, 14,
            15, 16, 17, 18, 19, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29,
            30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 46
        };

        private static readonly byte[] Switch =
        {
            1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };

        // Bits 0..15 contain Qe. The upper bytes select the next LPS and MPS states.
        // The top bit of each state's index is its MPS.
        private static readonly uint[] States = BuildStates();
        private static readonly byte[] LeadingZeros = BuildLeadingZeros();

        private static uint[] BuildStates()
        {
            var states = new uint[256];
            for (var mps = 0; mps <= 1; mps++)
            {
                for (var state = 0; state < Qe.Length; state++)
                {
                    var nextMps = Nmps[state] | (mps << 7);
                    var nextLps = Nlps[state] | ((mps ^ Switch[state]) << 7);
                    states[state | (mps << 7)] = Qe[state] | ((uint)nextLps << 16) | ((uint)nextMps << 24);
                }
            }

            return states;
        }

        private static byte[] BuildLeadingZeros()
        {
            var counts = new byte[256];
            counts[0] = 8;
            for (var value = 1; value < counts.Length; value++)
            {
                counts[value] = (byte)(counts[value >> 1] - 1);
            }

            return counts;
        }

        private readonly byte[] _data;
        private readonly uint[] _contexts;
        private int _position;
        private uint _a;
        private uint _c;
        private int _ct;

        public Jpeg2000StandardMqDecoder(byte[] data, int contextCount)
        {
            _data = new byte[(data?.Length ?? 0) + 2];
            if (data != null)
            {
                System.Buffer.BlockCopy(data, 0, _data, 0, data.Length);
            }

            _data[_data.Length - 2] = 0xFF;
            _data[_data.Length - 1] = 0xFF;
            _contexts = new uint[contextCount];
            ResetContexts();
            _c = (uint)_data[0] << 16;
            ByteIn();
            _c <<= 7;
            _ct -= 7;
            _a = 0x8000;
        }

        public void SetContextState(int context, byte state)
        {
            _contexts[context] = States[state];
        }

        public void ResetContexts()
        {
            for (var i = 0; i < _contexts.Length; i++)
            {
                _contexts[i] = States[0];
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public int Decode(int context)
        {
            var state = _contexts[context];
            var qe = (uint)(ushort)state;
            var a = _a - qe;
            var mps = (int)(state >> 31);
            bool lps;
            if ((_c >> 16) >= qe)
            {
                _c -= qe << 16;
                if (a >= 0x8000)
                {
                    _a = a;
                    return mps;
                }

                lps = a < qe;
            }
            else
            {
                lps = a >= qe;
                a = qe;
            }

            var next = lps ? (byte)(state >> 16) : (byte)(state >> 24);
            _contexts[context] = States[next];
            Renorm(a);
            return lps ? mps ^ 1 : mps;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private void Renorm(uint a)
        {
            var shift = a >= 0x4000 ? 1 : a >= 0x100 ? LeadingZeros[a >> 8] : 8 + LeadingZeros[a];
            _a = a << shift;
            while (shift > _ct)
            {
                _c <<= _ct;
                shift -= _ct;
                ByteIn();
            }

            _c <<= shift;
            _ct -= shift;
        }

        private void ByteIn()
        {
            var next = _data[_position + 1];
            if (_data[_position] == 0xFF)
            {
                if (next > 0x8F)
                {
                    _c += 0xFF00;
                    _ct = 8;
                }
                else
                {
                    _position++;
                    _c += (uint)next << 9;
                    _ct = 7;
                }
            }
            else
            {
                _position++;
                _c += (uint)next << 8;
                _ct = 8;
            }
        }
    }
}

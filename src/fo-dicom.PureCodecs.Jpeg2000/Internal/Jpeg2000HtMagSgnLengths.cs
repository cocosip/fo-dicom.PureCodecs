namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal
{
    internal static class Jpeg2000HtMagSgnLengths
    {
        public const int MaxQuadU = 16;
        public static readonly int[] Packed = CreateLengths();

        private static int[] CreateLengths()
        {
            var table = new int[(MaxQuadU + 1) * 256];
            for (var u = 1; u <= MaxQuadU; u++)
            {
                for (var rho = 1; rho < 16; rho++)
                {
                    for (var embedding = 0; embedding < 16; embedding++)
                    {
                        var packed = 0;
                        var count = 0;
                        for (var sample = 0; sample < 4; sample++)
                        {
                            var bits = ((rho >> sample) & 1) * (u - ((embedding >> sample) & 1));
                            packed |= bits << (5 * sample);
                            count += bits;
                        }

                        table[(u << 8) | (rho << 4) | embedding] = packed | (count << 20);
                    }
                }
            }

            return table;
        }
    }
}

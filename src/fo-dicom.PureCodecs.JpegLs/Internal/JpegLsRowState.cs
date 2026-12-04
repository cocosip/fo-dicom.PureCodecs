namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsRowState
    {
        internal JpegLsRowState(int current, int length, JpegLsContextModel model, JpegLsRunModeScanner scanner)
        {
            Current = current;
            Previous = current + length;
            Model = model;
            Scanner = scanner;
        }

        internal int Current;
        internal int Previous;
        internal readonly JpegLsContextModel Model;
        internal readonly JpegLsRunModeScanner Scanner;

        internal void Swap() { var old = Current; Current = Previous; Previous = old; }

        internal static JpegLsRowState[] Create(int rowLength, int components, JpegLsInterleaveMode interleave, JpegLsTraits traits)
        {
            var rows = new JpegLsRowState[components];
            var shared = interleave != JpegLsInterleaveMode.None ? new JpegLsContextModel(traits) : null;
            var runContexts = shared == null ? null : new[]
            {
                new JpegLsRunModeContext(0, traits.Range), new JpegLsRunModeContext(1, traits.Range)
            };
            var sharedScanner = interleave == JpegLsInterleaveMode.Sample ? new JpegLsRunModeScanner(traits, runContexts) : null;
            for (var component = 0; component < rows.Length; component++)
            {
                rows[component] = new JpegLsRowState(component * rowLength * 2, rowLength,
                    shared ?? new JpegLsContextModel(traits), sharedScanner ?? new JpegLsRunModeScanner(traits, runContexts));
            }
            return rows;
        }

    }
}

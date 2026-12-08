using System;
using System.Collections.Generic;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal static class Jpeg2000BlockProcessing
    {
        public static List<List<Jpeg2000EncodedBlock>> Encode(
            Jpeg2000StandardComponent component,
            Func<Jpeg2000StandardCodeBlock, PrecinctBand, int, int, Jpeg2000EncodedBlock> encode)
        {
            var result = new List<List<Jpeg2000EncodedBlock>>(component.Levels + 1);
            for (var resolution = 0; resolution <= component.Levels; resolution++)
            {
                var blocks = new List<Jpeg2000EncodedBlock>();
                foreach (var precinct in component.GetPrecincts(resolution))
                foreach (var band in component.GetBands(resolution, precinct))
                foreach (var block in band.CodeBlocks)
                {
                    blocks.Add(encode(block, band, resolution, precinct));
                }
                result.Add(blocks);
            }
            return result;
        }
    }
}

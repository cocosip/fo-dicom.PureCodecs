using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal static class Jpeg2000BlockProcessing
    {
        public static void For(int count, int samples, Action<int> process)
        {
            if (samples < 16384 || count < 4 || Environment.ProcessorCount == 1)
            {
                for (var i = 0; i < count; i++) process(i);
                return;
            }

            try
            {
                Parallel.For(0, count, process);
            }
            catch (AggregateException exceptions)
            {
                ExceptionDispatchInfo.Capture(exceptions.Flatten().InnerExceptions[0]).Throw();
                throw;
            }
        }

        public static List<List<Jpeg2000EncodedBlock>> Encode(
            Jpeg2000StandardComponent component,
            Func<Jpeg2000StandardCodeBlock, PrecinctBand, int, int, Jpeg2000EncodedBlock> encode)
        {
            var jobs = new List<(Jpeg2000StandardCodeBlock Block, PrecinctBand Band, int Resolution, int Precinct)>();
            var ends = new int[component.Levels + 1];
            for (var resolution = 0; resolution <= component.Levels; resolution++)
            {
                foreach (var precinct in component.GetPrecincts(resolution))
                foreach (var band in component.GetBands(resolution, precinct))
                foreach (var block in band.CodeBlocks)
                {
                    jobs.Add((block, band, resolution, precinct));
                }
                ends[resolution] = jobs.Count;
            }

            var encoded = new Jpeg2000EncodedBlock[jobs.Count];
            For(jobs.Count, component.Width * component.Height, index =>
            {
                var job = jobs[index];
                encoded[index] = encode(job.Block, job.Band, job.Resolution, job.Precinct);
            });

            var result = new List<List<Jpeg2000EncodedBlock>>(ends.Length);
            var start = 0;
            foreach (var end in ends)
            {
                var blocks = new List<Jpeg2000EncodedBlock>(end - start);
                for (var i = start; i < end; i++) blocks.Add(encoded[i]);
                result.Add(blocks);
                start = end;
            }
            return result;
        }
    }
}

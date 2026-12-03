using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

// The fo-dicom.Codecs reference codecs are native and are only safe to enter from
// one thread at a time: libjpeg-turbo's reallocating memory destination frees the
// managed array that fo-dicom.Codecs hands it as the JPEG output buffer when the
// encoded image outgrows the precomputed size, which corrupts the process heap.
// Every test that calls a reference codec joins this collection, and the
// collection runs isolated from the parallel pure-codec collections, so a
// reference-side corruption can no longer surface as a random failure in an
// unrelated test (the CI run that failed with "Not a JPEG file" in a native-only
// decode was this).
//
// ponytail: process-level isolation of the reference codecs would be stricter;
// add it if this collection still flakes after isolation.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NativeReferenceCollection
{
    public const string Name = "NativeReference";
}

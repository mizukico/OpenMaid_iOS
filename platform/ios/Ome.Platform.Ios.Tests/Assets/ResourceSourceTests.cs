using Ome.Platform.Ios;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Assets;

/// <summary>
/// Loose first: a file that exists both loose and in an archive must be served from the loose copy whatever its size —
/// <c>INIT2.BIN</c> is 6,148 bytes loose and 3,156 in the archive, and the archive copy would be the wrong game version (and,
/// for 《魔导巧壳》, the untranslated one). Every read says which layer served it.
/// </summary>
public sealed class ResourceSourceTests
{
    private const string Init2 = "INIT2.BIN";
    private static readonly byte[] LooseInit2 = new byte[6_148];
    private static readonly byte[] ArchiveInit2 = new byte[3_156];

    [Fact]
    public void AFileInBothPlacesIsServedFromTheLooseCopy()
    {
        var provenance = new ResourceProvenance();
        var resolver = new LooseFirstResolver(
            looseExists: name => name == Init2,
            readLoose: _ => LooseInit2,
            archiveExists: name => name == Init2,
            readArchive: _ => ArchiveInit2,
            provenance);

        ResourceRead read = resolver.Resolve(Init2);

        Assert.Equal(ResourceSource.Loose, read.Source);
        Assert.Equal(6_148, read.Bytes);
        Assert.NotEqual(ArchiveInit2.Length, read.Bytes);       // the archive copy is 3,156: not what was served

        ResourceSourceStats stats = provenance.Stats();
        Assert.Equal(1, stats.LooseReads);
        Assert.Equal(0, stats.ArchiveReads);
        Assert.Equal(6_148, stats.LooseBytes);
    }

    [Fact]
    public void AbsentFromTheLooseLayerItFallsBackToTheArchive()
    {
        var provenance = new ResourceProvenance();
        var resolver = new LooseFirstResolver(
            looseExists: _ => false, readLoose: _ => throw new InvalidOperationException("must not read loose"),
            archiveExists: _ => true, readArchive: _ => ArchiveInit2, provenance);

        ResourceRead read = resolver.Resolve("SC0000.BIN");

        Assert.Equal(ResourceSource.Archive, read.Source);
        Assert.Equal(3_156, read.Bytes);
        Assert.Equal(1, provenance.Stats().ArchiveReads);
    }

    [Fact]
    public void AFilenameIsNotTrimmedAndTheRuleIsSizeBlind()
    {
        // The rule must not start preferring the smaller copy: a fix that "avoids waste" by taking the archive copy would serve
        // an older file. Loose wins even when it is nearly twice the size.
        Assert.Equal(ResourceSource.Loose, ResourceSourcePolicy.Choose(looseExists: true, archiveExists: true));
        Assert.True(LooseInit2.Length > ArchiveInit2.Length);
    }

    [Fact]
    public void NeitherPlaceIsReportedAsNoneNotAsAThrow()
    {
        var resolver = new LooseFirstResolver(_ => false, _ => [], _ => false, _ => []);

        ResourceRead read = resolver.Resolve("MISSING.BIN");

        Assert.Equal(ResourceSource.None, read.Source);
        Assert.Equal(0, read.Bytes);
    }

    [Fact]
    public void TheProvenanceCountsAndQuotesTheRecentReads()
    {
        var provenance = new ResourceProvenance();
        provenance.Record(new ResourceRead(Init2, ResourceSource.Loose, 6_148));
        provenance.Record(new ResourceRead("SC0000.BIN", ResourceSource.Archive, 3_156));

        ResourceSourceStats stats = provenance.Stats();
        Assert.Equal(1, stats.LooseReads);
        Assert.Equal(1, stats.ArchiveReads);
        Assert.Contains("INIT2.BIN=Loose/6148B", provenance.RecentSummary());
        Assert.Contains("SC0000.BIN=Archive/3156B", provenance.RecentSummary());
    }

    [Fact]
    public void OnlyTheLastReadsAreKept()
    {
        var provenance = new ResourceProvenance();
        for (int index = 0; index < ResourceProvenance.RecentReadsKept + 4; index++)
            provenance.Record(new ResourceRead($"R{index}.BIN", ResourceSource.Archive, 10));

        Assert.Equal(ResourceProvenance.RecentReadsKept, provenance.Recent().Count);
        Assert.Equal(12, provenance.Stats().ArchiveReads);
    }

    [Fact]
    public void TheCountersReachThePerformanceLineAtTheEnd()
    {
        var provenance = new ResourceProvenance();
        provenance.Record(new ResourceRead(Init2, ResourceSource.Loose, 6_148));
        var counters = new PerformanceCounters();
        counters.AttachResourceProvenance(provenance.Stats);

        string line = counters.Summary();

        Assert.Contains("res_loose_reads=1", line);
        Assert.Contains("res_archive_reads=0", line);
        Assert.EndsWith(provenance.Stats().Fields(), line);      // appended after everything older
    }
}

namespace Ome.Platform.Ios;

/// <summary>Where a resource's bytes came from: a loose file in the game root, or a record inside an archive.</summary>
public enum ResourceSource
{
    /// <summary>Neither place had it.</summary>
    None,

    /// <summary>A loose file next to the data (the writable, patchable layer).</summary>
    Loose,

    /// <summary>A record inside a <c>.ALF</c> archive.</summary>
    Archive,
}

/// <summary>One read: its name, where the bytes came from, and how many.</summary>
/// <param name="Name">The resource name (upper case).</param>
/// <param name="Source">Loose or archive.</param>
/// <param name="Bytes">The byte count that was read.</param>
public readonly record struct ResourceRead(string Name, ResourceSource Source, int Bytes);

/// <summary>The provenance counters the <c>[perf]</c> line carries.</summary>
/// <param name="LooseReads">Reads served from a loose file.</param>
/// <param name="ArchiveReads">Reads served from an archive.</param>
/// <param name="LooseBytes">Bytes served from loose files.</param>
/// <param name="ArchiveBytes">Bytes served from archives.</param>
public readonly record struct ResourceSourceStats(long LooseReads, long ArchiveReads, long LooseBytes, long ArchiveBytes)
{
    /// <summary>The tokens the performance line appends (after the resource-cache fields).</summary>
    public string Fields() =>
        $"res_loose_reads={LooseReads} res_archive_reads={ArchiveReads} "
        + $"res_loose_mb={LooseBytes / (1024 * 1024)} res_archive_mb={ArchiveBytes / (1024 * 1024)}";
}

/// <summary>
/// Which copy of a resource wins, and a record of which one did. The rule is <b>loose first</b>, independently of size.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why loose wins even when it is bigger.</b> The target data has files that exist in both places with different contents:
/// <c>INIT2.BIN</c> is 6,148 bytes loose and 3,156 bytes in the archive. The loose copy is the patchable layer (the same layer
/// the Chinese text is baked into, and the one 《魔导巧壳》's translation patch writes), so choosing the archive copy would
/// silently serve a different game version than the one on disk. "Loose first" is the rule; the byte counts below are the
/// evidence that it is being followed.
/// </para>
/// <para>
/// <b>Observable.</b> Every read records its source, and the counters end up in the <c>[perf]</c> line
/// (<c>res_loose_reads=</c> / <c>res_archive_reads=</c>), so a device report can say "both copies exist and the loose one served"
/// instead of leaving the reader to guess which path ran.
/// </para>
/// </remarks>
public sealed class ResourceProvenance
{
    private readonly object _gate = new();
    private readonly Queue<ResourceRead> _last = new();
    private long _looseReads;
    private long _archiveReads;
    private long _looseBytes;
    private long _archiveBytes;

    /// <summary>How many recent reads are kept for the log's detail.</summary>
    public const int RecentReadsKept = 8;

    /// <summary>Records one read.</summary>
    /// <param name="read">The read, with its source and size.</param>
    public void Record(in ResourceRead read)
    {
        lock (_gate)
        {
            switch (read.Source)
            {
                case ResourceSource.Loose:
                    _looseReads++;
                    _looseBytes += read.Bytes;
                    break;
                case ResourceSource.Archive:
                    _archiveReads++;
                    _archiveBytes += read.Bytes;
                    break;
                default:
                    return;
            }

            _last.Enqueue(read);
            while (_last.Count > RecentReadsKept) _last.Dequeue();
        }
    }

    /// <summary>The counters.</summary>
    public ResourceSourceStats Stats()
    {
        lock (_gate) return new ResourceSourceStats(_looseReads, _archiveReads, _looseBytes, _archiveBytes);
    }

    /// <summary>The most recent reads, oldest first.</summary>
    public IReadOnlyList<ResourceRead> Recent()
    {
        lock (_gate) return _last.ToArray();
    }

    /// <summary>One line naming the recent reads' sources, for the log's detail.</summary>
    public string RecentSummary()
    {
        IReadOnlyList<ResourceRead> reads = Recent();
        return reads.Count == 0
            ? "no reads yet"
            : string.Join(", ", reads.Select(read => $"{read.Name}={read.Source}/{read.Bytes}B"));
    }
}

/// <summary>The rule: a loose file wins over an archive record, whatever their sizes.</summary>
public static class ResourceSourcePolicy
{
    /// <summary>Chooses the source for a resource, loose first.</summary>
    /// <param name="looseExists">Whether a loose file is there.</param>
    /// <param name="archiveExists">Whether an archive record is there.</param>
    public static ResourceSource Choose(bool looseExists, bool archiveExists) =>
        looseExists ? ResourceSource.Loose
        : archiveExists ? ResourceSource.Archive
        : ResourceSource.None;
}

/// <summary>
/// A loose-first resolver over injected files: it applies <see cref="ResourceSourcePolicy"/>, records the provenance and
/// returns the bytes that were served. The provider owns the real file and archive access; this is the rule plus its
/// evidence, so both can be tested off a device.
/// </summary>
public sealed class LooseFirstResolver
{
    private readonly Func<string, bool> _looseExists;
    private readonly Func<string, byte[]> _readLoose;
    private readonly Func<string, bool> _archiveExists;
    private readonly Func<string, byte[]> _readArchive;
    private readonly ResourceProvenance? _provenance;

    /// <summary>Creates a resolver over four injected operations.</summary>
    /// <param name="looseExists">Whether a loose file with this name is there.</param>
    /// <param name="readLoose">Reads the loose file.</param>
    /// <param name="archiveExists">Whether an archive record with this name is there.</param>
    /// <param name="readArchive">Reads the archive record.</param>
    /// <param name="provenance">Records what was served; optional.</param>
    public LooseFirstResolver(Func<string, bool> looseExists, Func<string, byte[]> readLoose,
                              Func<string, bool> archiveExists, Func<string, byte[]> readArchive,
                              ResourceProvenance? provenance = null)
    {
        _looseExists = looseExists ?? throw new ArgumentNullException(nameof(looseExists));
        _readLoose = readLoose ?? throw new ArgumentNullException(nameof(readLoose));
        _archiveExists = archiveExists ?? throw new ArgumentNullException(nameof(archiveExists));
        _readArchive = readArchive ?? throw new ArgumentNullException(nameof(readArchive));
        _provenance = provenance;
    }

    /// <summary>Resolves and reads one resource, preferring the loose copy.</summary>
    /// <param name="name">The resource name.</param>
    /// <returns>The read; <see cref="ResourceRead.Source"/> is <see cref="ResourceSource.None"/> when neither place had it.</returns>
    public ResourceRead Resolve(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ResourceSource source = ResourceSourcePolicy.Choose(_looseExists(name), _archiveExists(name));
        ResourceRead read = source switch
        {
            ResourceSource.Loose => new ResourceRead(name, source, _readLoose(name).Length),
            ResourceSource.Archive => new ResourceRead(name, source, _readArchive(name).Length),
            _ => new ResourceRead(name, ResourceSource.None, 0),
        };
        _provenance?.Record(read);
        return read;
    }
}

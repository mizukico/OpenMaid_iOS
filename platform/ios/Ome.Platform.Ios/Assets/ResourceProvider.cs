using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ome.Platform.Ios;

/// <summary>What a resource's bytes are, judged by the bytes themselves (magic), not by its name.</summary>
public enum ResourceKind
{
    /// <summary>Not judged yet, or a header none of the known magics matches.</summary>
    Unknown,

    /// <summary>An AGF picture: <c>ACGF</c>, or AGF version 1/2 (a type dword at +4 and zero at +8).</summary>
    Image,

    /// <summary>Audio: an <c>OggS</c> stream or a <c>RIFF</c> (WAV) file.</summary>
    Audio,

    /// <summary>An S4IC script: starts with <c>SYS4</c> (<c>SYS4438 </c> in this release).</summary>
    Script,

    /// <summary>A movie: an MPEG program stream (<c>00 00 01 BA</c>).</summary>
    Movie,
}

/// <summary>Why a resource lookup or read failed. Every path returns one of these instead of throwing.</summary>
public enum ResourceError
{
    /// <summary>No error.</summary>
    None,

    /// <summary>The packed id or name is not in any catalog (and no loose file carries it).</summary>
    NotFound,

    /// <summary>The catalog is in place but the archive file it names is missing.</summary>
    ArchiveMissing,

    /// <summary>The requested range does not lie inside the archive file.</summary>
    OutOfRange,

    /// <summary>The archive could not be opened or read (I/O).</summary>
    ReadFailed,
}

/// <summary>One resolved resource: where it lives and what it is expected to be.</summary>
/// <param name="Name">The catalog name (or the loose file name).</param>
/// <param name="Archive">The archive file name, or <c>null</c> for a loose file in the game root.</param>
/// <param name="PackedId">The packed id that selected it, or <c>null</c> when it was found by name.</param>
/// <param name="Offset">Byte offset inside the archive (0 for a loose file).</param>
/// <param name="Size">Byte length.</param>
/// <param name="KindHint">The kind the name's extension suggests; the magic decides for real.</param>
/// <param name="Layer">Loose files are the GBK translation layer; archive copies are the CP932 original.</param>
public sealed record ResourceHandle(
    string Name,
    string? Archive,
    long? PackedId,
    long Offset,
    long Size,
    ResourceKind KindHint,
    Sys4TextLayer Layer);

/// <summary>The outcome of a lookup or read: a value, or a failure reason with a human-readable message.</summary>
/// <typeparam name="T">What the call returns on success.</typeparam>
/// <param name="Ok">Whether it succeeded.</param>
/// <param name="Value">The value on success; default otherwise.</param>
/// <param name="Error">The failure reason.</param>
/// <param name="Message">One line describing the failure (empty on success).</param>
public sealed record ResourceResult<T>(bool Ok, T? Value, ResourceError Error, string Message)
{
    /// <summary>A successful result.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The result.</returns>
    public static ResourceResult<T> Success(T value) => new(true, value, ResourceError.None, string.Empty);

    /// <summary>A failed result.</summary>
    /// <param name="error">The reason.</param>
    /// <param name="message">One line for the log.</param>
    /// <returns>The result.</returns>
    public static ResourceResult<T> Failure(ResourceError error, string message) => new(false, default, error, message);
}

/// <summary>Bytes read for a resource, with the kind the magic showed and the layer they came from.</summary>
/// <param name="Bytes">The bytes (a header or a whole resource).</param>
/// <param name="Kind">The kind the magic shows.</param>
/// <param name="Layer">The layer the bytes came from.</param>
public sealed record ResourceBytes(byte[] Bytes, ResourceKind Kind, Sys4TextLayer Layer);

/// <summary>Counters the provider updates as it reads, so a test can prove a read was streaming.</summary>
public sealed class ReadStatistics
{
    /// <summary>Bytes handed out so far.</summary>
    public long BytesRead { get; internal set; }

    /// <summary>Read calls so far.</summary>
    public int Reads { get; internal set; }

    internal void Add(int bytes)
    {
        BytesRead += bytes;
        Reads++;
    }
}

/// <summary>
/// The cache hook for the runtime's byte-budget LRU. The provider asks it before reading a whole resource and stores
/// what it read, but never evicts or decides a budget: that policy belongs to the runtime.
/// </summary>
public interface IResourceCache
{
    /// <summary>Looks a resource up by its cache key (catalog name, upper case).</summary>
    /// <param name="key">The key.</param>
    /// <param name="bytes">The cached bytes when found.</param>
    /// <returns>Whether it was cached.</returns>
    bool TryGet(string key, out byte[] bytes);

    /// <summary>Stores the bytes just read.</summary>
    /// <param name="key">The key.</param>
    /// <param name="bytes">The bytes.</param>
    void Put(string key, byte[] bytes);
}

/// <summary>
/// Resolves packed ids and names to an archive position and reads resources on demand.
/// </summary>
/// <remarks>
/// <para>
/// The catalog is SYS4INI (pack 0) plus any <c>APPEND0N.AAI</c> mounts (packs 1..4); a packed id is
/// <c>(pack &lt;&lt; 24) | index</c>. A name that no catalog holds falls back to a loose file in the game root (for
/// example <c>SYS4INI.BIN</c>, which is the catalog itself and therefore not a record in it).
/// </para>
/// <para>
/// Reads are streamed: the archive is opened read-only (<see cref="FileMode.Open"/> + <see cref="FileAccess.Read"/>)
/// and the provider seeks to the resource, so a 1 KB header of a 9 MB OGG reads 1 KB, never the whole file and never
/// the 6.5 GB archive. The provider keeps no eviction policy; the runtime's LRU plugs in through
/// <see cref="IResourceCache"/>.
/// </para>
/// </remarks>
public sealed class ResourceProvider
{
    private readonly string _root;
    private readonly Sys4Catalog _index;
    private readonly Dictionary<string, ResourceHandle> _byName;
    private readonly Dictionary<int, Sys4Catalog> _appendPacks = new();
    private readonly Dictionary<string, long> _rootFiles;
    /// <summary>lowercase name → the real name on disk, for a loose file the disk wrote in another case (read side only).</summary>
    private readonly Dictionary<string, string> _rootFilesByLower = new(StringComparer.Ordinal);
    private readonly List<string> _ambiguousLowerNames = [];
    private readonly IResourceCache? _cache;

    private ResourceProvider(string root, Sys4Catalog index, IResourceCache? cache, ReadStatistics? statistics)
    {
        _root = root;
        _index = index;
        _cache = cache;
        Statistics = statistics;
        // Case-sensitive on purpose: the exact-name probe must match what iOS sees, and the real name is chosen by the
        // lowercase index below, never by a case-insensitive dictionary hit.
        _rootFiles = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(root))
        {
            string name = Path.GetFileName(file);
            _rootFiles[name] = new FileInfo(file).Length;
            // Two files that differ only by case cannot both be chosen: remember the collision and never guess.
            string key = name.ToLowerInvariant();
            if (_rootFilesByLower.TryGetValue(key, out string? existing))
            {
                if (!_ambiguousLowerNames.Contains(key))
                {
                    _ambiguousLowerNames.Add(key);
                }
            }
            else
            {
                _rootFilesByLower[key] = name;
            }
        }

        _byName = new Dictionary<string, ResourceHandle>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < index.Records.Count; i++)
        {
            Sys4CatalogRecord record = index.Records[i];
            if (record.Name == "@" || record.Name.Length == 0)
            {
                continue;
            }
            // A loose file with the same name shadows the archive copy (the engine loads loose first). The exact name
            // wins; a unique case-insensitive match is used under its real name, so a lower-case copy still loads on iOS.
            string? loose = FindRootFile(record.Name);
            _byName[record.Name] = loose is not null && _rootFiles.TryGetValue(loose, out long looseSize)
                ? Handle(loose, null, i, 0, looseSize, Sys4TextLayer.Loose)
                : Handle(record.Name, index.Archives[record.ArchiveId], i, record.Offset, record.Size,
                    Sys4TextLayer.Archive);
        }
    }

    /// <summary>The real loose-file name for a catalog name: exact first, then a unique case-insensitive match.</summary>
    private string? FindRootFile(string name)
    {
        if (_rootFiles.ContainsKey(name))
        {
            return name;
        }

        string key = name.ToLowerInvariant();
        if (_ambiguousLowerNames.Contains(key))
        {
            return null;                     // two case variants: refuse to pick one, fall back to the archive copy
        }

        return _rootFilesByLower.TryGetValue(key, out string? real) ? real : null;
    }

    /// <summary>Read counters, when the caller asked for them (a test uses them to prove streaming).</summary>
    public ReadStatistics? Statistics { get; }

    /// <summary>Opens the provider over a game directory, reading <c>SYS4INI.BIN</c> from it.</summary>
    /// <param name="gameRoot">The directory that holds the flat game files.</param>
    /// <param name="cache">Optional cache hook (the runtime's LRU); the provider never evicts.</param>
    /// <param name="statistics">Optional read counters.</param>
    /// <returns>The provider.</returns>
    /// <exception cref="FileNotFoundException"><c>SYS4INI.BIN</c> is missing or unreadable.</exception>
    /// <exception cref="InvalidDataException"><c>SYS4INI.BIN</c> does not parse.</exception>
    public static ResourceProvider Open(string gameRoot, IResourceCache? cache = null, ReadStatistics? statistics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        string root = Path.GetFullPath(gameRoot);
        // Exact name first; a unique case-insensitive match opens under its real name (iOS file systems match case).
        GameFileMatch catalog = GameFileLookup.FindIn(root, "SYS4INI.BIN");
        if (!catalog.Found)
        {
            throw new FileNotFoundException(
                catalog.IsAmbiguous ? "SYS4INI.BIN: " + catalog.Note
                                    : $"SYS4INI.BIN was not found under {root}",
                Path.Combine(root, "SYS4INI.BIN"));
        }

        return new ResourceProvider(root, Sys4Catalog.Load(catalog.Path!), cache, statistics);
    }

    /// <summary>Resolves a packed id: high byte selects the catalog, low 24 bits index it.</summary>
    /// <param name="packedId">The id the scripts carry.</param>
    /// <returns>The handle, or a failure reason.</returns>
    public ResourceResult<ResourceHandle> Resolve(long packedId)
    {
        int pack = (int)((packedId >> 24) & 0xFF);
        long index = packedId & 0xFFFFFF;
        Sys4Catalog catalog;
        if (pack == 0)
        {
            catalog = _index;
        }
        else if (pack > 0 && pack < 0x80)
        {
            Sys4Catalog? mounted = MountAppend(pack);
            if (mounted is null)
            {
                return ResourceResult<ResourceHandle>.Failure(ResourceError.NotFound,
                    $"packed id 0x{packedId:x8}: append pack {pack} is not mounted (no APPEND0{pack}.AAI)");
            }
            catalog = mounted;
        }
        else
        {
            return ResourceResult<ResourceHandle>.Failure(ResourceError.NotFound, $"packed id 0x{packedId:x8}: invalid pack {pack}");
        }
        if (index < 0 || index >= catalog.Records.Count)
        {
            return ResourceResult<ResourceHandle>.Failure(ResourceError.NotFound,
                $"packed id 0x{packedId:x8}: index {index} is outside {catalog.Records.Count} records");
        }
        Sys4CatalogRecord record = catalog.Records[(int)index];
        if (record.Name is "" or "@")
        {
            return ResourceResult<ResourceHandle>.Failure(ResourceError.NotFound,
                $"packed id 0x{packedId:x8}: record {index} is a placeholder");
        }
        string archive = record.ArchiveId >= 0 && record.ArchiveId < catalog.Archives.Count
            ? catalog.Archives[record.ArchiveId]
            : string.Empty;
        // Loose-first, exactly as the engine loads: a loose file with the record's name shadows the archive copy. The
        // exact name wins; a unique case-insensitive match is used under its real name (iOS matches case).
        string? looseRecord = FindRootFile(record.Name);
        if (looseRecord is not null && _rootFiles.TryGetValue(looseRecord, out long looseSize))
        {
            return ResourceResult<ResourceHandle>.Success(
                Handle(looseRecord, null, packedId, 0, looseSize, Sys4TextLayer.Loose));
        }
        return ResourceResult<ResourceHandle>.Success(
            Handle(record.Name, archive.Length == 0 ? null : archive, packedId, record.Offset, record.Size,
                Sys4TextLayer.Archive));
    }

    /// <summary>Finds a resource by name: a catalog record, a loose file in the root, case-insensitively.</summary>
    /// <param name="name">The resource name, e.g. <c>SYSTEM4.BIN</c> or <c>BGM002.OGG</c>.</param>
    /// <returns>The handle, or a failure reason.</returns>
    public ResourceResult<ResourceHandle> Resolve(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_byName.TryGetValue(name, out ResourceHandle? known))
        {
            return ResourceResult<ResourceHandle>.Success(known);
        }
        string? looseName = FindRootFile(name);
        if (looseName is not null && _rootFiles.TryGetValue(looseName, out long rootSize))
        {
            return ResourceResult<ResourceHandle>.Success(
                Handle(looseName, null, null, 0, rootSize, Sys4TextLayer.Loose));
        }
        return ResourceResult<ResourceHandle>.Failure(ResourceError.NotFound, $"resource '{name}' is not in the catalog or the root");
    }

    /// <summary>Reads the first <paramref name="count"/> bytes of a resource and judges the kind by the magic.</summary>
    /// <param name="handle">The resource.</param>
    /// <param name="count">How many bytes (a header probe is 16).</param>
    /// <returns>The bytes and their kind, or a failure reason.</returns>
    public ResourceResult<ResourceBytes> ReadHeader(ResourceHandle handle, int count = 16)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ResourceResult<byte[]> read = ReadAt(handle.Archive, handle.Offset, Math.Min(count, (int)Math.Min(handle.Size, int.MaxValue)),
            handle.Name);
        return read.Ok
            ? ResourceResult<ResourceBytes>.Success(new ResourceBytes(read.Value!, DetectKind(read.Value!), handle.Layer))
            : ResourceResult<ResourceBytes>.Failure(read.Error, read.Message);
    }

    /// <summary>Reads a whole resource (through the cache when one is registered), streaming from the archive.</summary>
    /// <param name="handle">The resource.</param>
    /// <returns>The bytes, or a failure reason.</returns>
    public ResourceResult<ResourceBytes> ReadAll(ResourceHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        string key = handle.Name.ToUpperInvariant();
        if (_cache is not null && _cache.TryGet(key, out byte[] cached))
        {
            return ResourceResult<ResourceBytes>.Success(new ResourceBytes(cached, DetectKind(cached), handle.Layer));
        }
        if (handle.Size <= 0 || handle.Size > int.MaxValue)
        {
            return ResourceResult<ResourceBytes>.Failure(ResourceError.OutOfRange,
                $"resource '{handle.Name}': size {handle.Size} cannot be read in one buffer");
        }
        ResourceResult<byte[]> read = ReadAt(handle.Archive, handle.Offset, (int)handle.Size, handle.Name);
        if (!read.Ok)
        {
            return ResourceResult<ResourceBytes>.Failure(read.Error, read.Message);
        }
        _cache?.Put(key, read.Value!);
        return ResourceResult<ResourceBytes>.Success(new ResourceBytes(read.Value!, DetectKind(read.Value!), handle.Layer));
    }

    /// <summary>Opens a read-only stream over just this resource's range, for callers that decode incrementally.</summary>
    /// <param name="handle">The resource.</param>
    /// <returns>The stream, or a failure reason.</returns>
    public ResourceResult<Stream> OpenStream(ResourceHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ResourceResult<FileStream> opened = OpenArchive(handle.Archive, handle.Name);
        if (!opened.Ok)
        {
            return ResourceResult<Stream>.Failure(opened.Error, opened.Message);
        }
        FileStream stream = opened.Value!;
        if (handle.Offset < 0 || handle.Size < 0 || handle.Offset + handle.Size > stream.Length)
        {
            stream.Dispose();
            return ResourceResult<Stream>.Failure(ResourceError.OutOfRange,
                $"'{handle.Name}': {handle.Offset}+{handle.Size} is past {stream.Length} bytes");
        }
        stream.Seek(handle.Offset, SeekOrigin.Begin);
        return ResourceResult<Stream>.Success(new SliceStream(stream, handle.Size, Statistics));
    }

    /// <summary>Reads a byte range out of an archive (or a loose file when <paramref name="archive"/> is null).</summary>
    /// <param name="archive">Archive file name, or <c>null</c> for a loose file.</param>
    /// <param name="offset">Byte offset.</param>
    /// <param name="size">Byte count.</param>
    /// <param name="looseName">The loose file's name, when <paramref name="archive"/> is <c>null</c>.</param>
    /// <returns>The bytes, or a failure reason.</returns>
    public ResourceResult<byte[]> ReadAt(string? archive, long offset, int size, string? looseName = null)
    {
        if (size < 0)
        {
            return ResourceResult<byte[]>.Failure(ResourceError.OutOfRange, "negative read size");
        }
        ResourceResult<FileStream> opened = OpenArchive(archive, looseName);
        if (!opened.Ok)
        {
            return ResourceResult<byte[]>.Failure(opened.Error, opened.Message);
        }
        using FileStream stream = opened.Value!;
        if (offset < 0 || offset + size > stream.Length)
        {
            return ResourceResult<byte[]>.Failure(ResourceError.OutOfRange,
                $"read {offset}+{size} is past {stream.Length} bytes of {archive ?? "<loose>"}");
        }
        stream.Seek(offset, SeekOrigin.Begin);
        byte[] buffer = new byte[size];
        int read = 0;
        while (read < size)
        {
            int n = stream.Read(buffer, read, size - read);
            if (n == 0)
            {
                break;
            }
            read += n;
        }
        Statistics?.Add(read);
        return read == size
            ? ResourceResult<byte[]>.Success(buffer)
            : ResourceResult<byte[]>.Failure(ResourceError.ReadFailed, $"short read: {read} of {size} bytes");
    }

    /// <summary>Judges a resource's kind from its first bytes.</summary>
    /// <param name="header">At least 4 bytes (12 for the AGF test).</param>
    /// <returns>The kind.</returns>
    public static ResourceKind DetectKind(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 4 && header[..4].SequenceEqual("ACGF"u8))
        {
            return ResourceKind.Image;
        }
        if (header.Length >= 12 &&
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]) is 1 or 2 &&
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]) == 0)
        {
            return ResourceKind.Image;
        }
        if (header.Length >= 4 && (header[..4].SequenceEqual("OggS"u8) || header[..4].SequenceEqual("RIFF"u8)))
        {
            return ResourceKind.Audio;
        }
        if (header.Length >= 4 && header[..4].SequenceEqual("SYS4"u8))
        {
            return ResourceKind.Script;
        }
        if (header.Length >= 4 && header[..4].SequenceEqual(new byte[] { 0x00, 0x00, 0x01, 0xBA }))
        {
            return ResourceKind.Movie;
        }
        return ResourceKind.Unknown;
    }

    private static ResourceKind KindOfName(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".AGF" => ResourceKind.Image,
        ".OGG" or ".WAV" => ResourceKind.Audio,
        ".MPG" or ".MPEG" => ResourceKind.Movie,
        ".BIN" => ResourceKind.Script,
        _ => ResourceKind.Unknown,
    };

    private static ResourceHandle Handle(string name, string? archive, long? packedId, long offset, long size,
        Sys4TextLayer layer) => new(name, archive, packedId, offset, size, KindOfName(name), layer);

    private ResourceResult<FileStream> OpenArchive(string? archive, string? looseName = null)
    {
        if (archive is null)
        {
            if (looseName is null || !_rootFiles.ContainsKey(looseName))
            {
                return ResourceResult<FileStream>.Failure(ResourceError.NotFound,
                    $"loose file '{looseName ?? "?"}' is not in the game root");
            }
            archive = looseName;
        }
        string path = Path.Combine(_root, archive);
        if (!File.Exists(path))
        {
            return ResourceResult<FileStream>.Failure(ResourceError.ArchiveMissing, $"file '{archive}' is missing under the game root");
        }
        try
        {
            return ResourceResult<FileStream>.Success(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                1, FileOptions.RandomAccess));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return ResourceResult<FileStream>.Failure(ResourceError.ReadFailed, $"cannot open '{archive}': {error.Message}");
        }
    }

    private Sys4Catalog? MountAppend(int pack)
    {
        if (_appendPacks.TryGetValue(pack, out Sys4Catalog? mounted))
        {
            return mounted;
        }
        string path = Path.Combine(_root, $"APPEND0{pack}.AAI");
        try
        {
            mounted = Sys4Catalog.Load(path);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
        _appendPacks[pack] = mounted;
        return mounted;
    }

    /// <summary>A read-only window over an open archive: it ends at the resource's size and never seeks outside it.</summary>
    private sealed class SliceStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _length;
        private readonly ReadStatistics? _statistics;
        private long _position;

        public SliceStream(FileStream inner, long length, ReadStatistics? statistics)
        {
            _inner = inner;
            _length = length;
            _statistics = statistics;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(Span<byte> buffer)
        {
            int wanted = (int)Math.Min(buffer.Length, _length - _position);
            if (wanted <= 0)
            {
                return 0;
            }
            int read = _inner.Read(buffer[..wanted]);
            _position += read;
            _statistics?.Add(read);
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The resource provider (#W115): packed ids and names resolve to an archive position, reads are streamed (a 1 KB
/// header of a 9 MB OGG reads 1 KB), and every failure path answers instead of throwing. Runs against the real,
/// read-only game data when this machine has it.
/// </summary>
public sealed class ResourceProviderTests
{
    private static readonly string RealData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static ResourceProvider Open(ReadStatistics? statistics = null, IResourceCache? cache = null) =>
        ResourceProvider.Open(RealData, cache, statistics);

    [Fact]
    public void NineRealIdsResolveToTheirArchivePositionAndMagic()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        ResourceProvider resources = Open();

        // Images: set-texture ids 43/44/45 (DATA1, AGF v1).
        (long Id, string Name, string? Archive, long Offset, long Size, ResourceKind Kind)[] expected =
        [
            (43, "SO020A.AGF", "DATA1.ALF", 462_600, 9_298, ResourceKind.Image),
            (44, "SO020B.AGF", "DATA1.ALF", 471_898, 10_383, ResourceKind.Image),
            (45, "SO020C.AGF", "DATA1.ALF", 482_281, 9_429, ResourceKind.Image),
            // Audio: play-sound-effect 38, play-voice 326/327.
            (38, "SE002.WAV", "DATA1.ALF", 338_128, 70_700, ResourceKind.Audio),
            (326, "CHI0001.OGG", "DATA4.ALF", 15_576, 23_535, ResourceKind.Audio),
            (327, "CHI0002.OGG", "DATA4.ALF", 39_111, 42_694, ResourceKind.Audio),
            // Scripts: the root, the prologue, INIT2.
            (0, "SYSTEM4.BIN", null, 0, 14_400, ResourceKind.Script),
            (323, "SC0000.BIN", null, 0, 241_188, ResourceKind.Script),
            (21_254, "INIT2.BIN", null, 0, 6_148, ResourceKind.Script),
        ];

        foreach ((long id, string name, string? archive, long offset, long size, ResourceKind kind) in expected)
        {
            ResourceResult<ResourceHandle> resolved = resources.Resolve(id);
            Assert.True(resolved.Ok, $"id {id}: {resolved.Message}");
            ResourceHandle handle = resolved.Value!;
            Assert.Equal(name, handle.Name);
            Assert.Equal(archive, handle.Archive);
            Assert.Equal(offset, handle.Offset);
            Assert.Equal(size, handle.Size);

            ResourceResult<ResourceBytes> header = resources.ReadHeader(handle);
            Assert.True(header.Ok, $"id {id}: {header.Message}");
            Assert.Equal(kind, header.Value!.Kind);
        }
    }

    [Fact]
    public void HeaderReadOfALargeResourceIsStreaming()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        var statistics = new ReadStatistics();
        ResourceProvider resources = Open(statistics);

        ResourceResult<ResourceHandle> resolved = resources.Resolve(1); // BGM002.OGG, 9,763,579 bytes
        Assert.True(resolved.Ok);
        ResourceHandle handle = resolved.Value!;
        Assert.Equal("BGM002.OGG", handle.Name);
        Assert.True(handle.Size > 9_000_000, $"expected a multi-MB resource, got {handle.Size}");

        ResourceResult<ResourceBytes> header = resources.ReadHeader(handle, 1024);

        Assert.True(header.Ok);
        Assert.Equal(ResourceKind.Audio, header.Value!.Kind);
        Assert.Equal("OggS"u8.ToArray(), header.Value.Bytes[..4]);
        // 1024 bytes were handed out for a 9.7 MB resource: the archive was seeked, not read.
        Assert.Equal(1_024, statistics.BytesRead);
        Assert.Equal(1, statistics.Reads);

        // The same through a windowed stream.
        ResourceResult<Stream> opened = resources.OpenStream(handle);
        Assert.True(opened.Ok);
        using (Stream stream = opened.Value!)
        {
            byte[] buffer = new byte[1024];
            int read = stream.Read(buffer, 0, buffer.Length);
            Assert.Equal(1024, read);
            Assert.Equal(2_048, statistics.BytesRead);
        }
    }

    [Fact]
    public void NamesResolveThroughTheCatalogAndTheGameRoot()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        ResourceProvider resources = Open();

        ResourceResult<ResourceHandle> system4 = resources.Resolve("SYSTEM4.BIN");
        Assert.True(system4.Ok);
        Assert.Equal(14_400, system4.Value!.Size);
        Assert.Null(system4.Value.Archive);            // loose file shadows the archive copy
        Assert.Equal(Sys4TextLayer.Loose, system4.Value.Layer);

        // The catalog itself is not a record in it: the root fallback has to answer.
        ResourceResult<ResourceHandle> index = resources.Resolve("SYS4INI.BIN");
        Assert.True(index.Ok);
        Assert.Equal(447_630, index.Value!.Size);
        Assert.Null(index.Value.Archive);

        ResourceResult<ResourceHandle> bgm = resources.Resolve("bgm002.ogg"); // case-insensitive
        Assert.True(bgm.Ok);
        Assert.Equal("DATA3.ALF", bgm.Value!.Archive);
    }

    [Fact]
    public void FailuresAreReportedNotThrown()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        ResourceProvider resources = Open();

        Assert.Equal(ResourceError.NotFound, resources.Resolve(0x7F000001).Error);   // invalid pack selector
        Assert.Equal(ResourceError.NotFound, resources.Resolve(0x00FFFFFF).Error);   // index past the table
        Assert.Equal(ResourceError.NotFound, resources.Resolve("no-such-resource.xyz").Error);
        Assert.Equal(ResourceError.OutOfRange, resources.ReadAt("DATA1.ALF", long.MaxValue / 2, 16).Error);
        Assert.Equal(ResourceError.ArchiveMissing, resources.ReadAt("NOPE.ALF", 0, 16).Error);

        // A loose resource has no archive to open for a raw range read.
        Assert.Equal(ResourceError.NotFound, resources.ReadAt(null, 0, 16).Error);
    }

    [Fact]
    public void WholeReadsGoThroughTheCacheHook()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        var statistics = new ReadStatistics();
        var cache = new CountingCache();
        ResourceProvider resources = Open(statistics, cache);

        ResourceResult<ResourceHandle> resolved = resources.Resolve(326); // CHI0001.OGG, 23,535 bytes
        Assert.True(resolved.Ok);
        ResourceHandle handle = resolved.Value!;

        ResourceResult<ResourceBytes> first = resources.ReadAll(handle);
        Assert.True(first.Ok);
        Assert.Equal(ResourceKind.Audio, first.Value!.Kind);
        Assert.Equal(handle.Size, statistics.BytesRead);
        Assert.Equal(1, cache.Puts);

        ResourceResult<ResourceBytes> second = resources.ReadAll(handle);
        Assert.True(second.Ok);
        Assert.Equal(handle.Size, statistics.BytesRead);   // cache hit: nothing was read again
        Assert.Equal(1, cache.Puts);
        Assert.Equal(1, cache.Hits);
    }

    private sealed class CountingCache : IResourceCache
    {
        private readonly Dictionary<string, byte[]> _items = new(StringComparer.Ordinal);

        public int Puts { get; private set; }
        public int Hits { get; private set; }

        public bool TryGet(string key, out byte[] bytes)
        {
            if (_items.TryGetValue(key, out byte[]? found))
            {
                Hits++;
                bytes = found;
                return true;
            }
            bytes = Array.Empty<byte>();
            return false;
        }

        public void Put(string key, byte[] bytes)
        {
            Puts++;
            _items[key] = bytes;
        }
    }
}

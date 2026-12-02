namespace Ome.Platform.Ios.Tests;

public sealed class AnyCaseNameResolverTests
{
    [Fact]
    public void Find_ReturnsTheNameAsWrittenWhenItExists()
    {
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "games");
        string written = container.Write(Path.Combine(directory, "SYS4INI.BIN"));

        var resolver = new AnyCaseNameResolver(namesMatchExactly: true);
        Assert.Equal(written, resolver.Find(directory, "SYS4INI.BIN"));
        Assert.True(resolver.Exists(directory, "SYS4INI.BIN"));
    }

    [Fact]
    public void Find_ResolvesADifferentCaseOnACaseSensitiveContainer()
    {
        // The iOS case: the catalog on disk is lower case, the engine asks for the catalog's recorded name. AGE ran on
        // Windows, where any case matched, so the port has to match it here. A development host's own file system is
        // case-blind, so the exact-case probes stand in for the device's.
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "games", "koukaku");
        string onDisk = container.Write(Path.Combine(directory, "sys4ini.bin"));
        var resolver = new AnyCaseNameResolver(namesMatchExactly: true)
        {
            ExistsProbe = _ => false,
            DirectoryProbe = _ => true,
        };

        string? found = resolver.Find(directory, "SYS4INI.BIN");

        Assert.NotNull(found);
        Assert.Equal(onDisk, found, ignoreCase: false);
        Assert.Equal("sys4ini.bin", Path.GetFileName(found));
    }

    [Fact]
    public void Find_DoesNotListTheDirectoryWhenTheFileSystemMatchesNamesItself()
    {
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "games");
        container.Write(Path.Combine(directory, "OTHER.BIN"));
        var resolver = new AnyCaseNameResolver(namesMatchExactly: false)
        {
            ExistsProbe = _ => false,
            DirectoryProbe = _ => true,
        };

        Assert.Null(resolver.Find(directory, "SYS4INI.BIN"));
    }

    [Fact]
    public void Find_ReturnsNullWhenNothingMatches()
    {
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "games");
        container.Write(Path.Combine(directory, "OTHER.BIN"));

        var resolver = new AnyCaseNameResolver(namesMatchExactly: true);
        Assert.Null(resolver.Find(directory, "SYS4INI.BIN"));
        Assert.Null(resolver.Find(Path.Combine(container.Home, "missing"), "SYS4INI.BIN"));
    }

    [Fact]
    public void Find_LeavesMatchingToTheFileSystemWhenItMatchesItself()
    {
        // A host whose file system matches names case-blind (Windows, macOS): a miss really is a miss, and the folder
        // is not listed again on every lookup.
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "games");
        container.Write(Path.Combine(directory, "OTHER.BIN"));

        var resolver = new AnyCaseNameResolver(namesMatchExactly: false);
        Assert.Null(resolver.Find(directory, "SYS4INI.BIN"));
        Assert.False(resolver.NamesMatchExactly);
    }

    [Fact]
    public void Find_RefusesANameThatIsAPath()
    {
        using var container = new TestContainer();
        var resolver = new AnyCaseNameResolver();
        Assert.ThrowsAny<ArgumentException>(() => resolver.Find(container.Home, "games/SYS4INI.BIN"));
        Assert.ThrowsAny<ArgumentException>(() => resolver.Find(container.Home, "games\\SYS4INI.BIN"));
    }

    [Fact]
    public void Enumerate_MatchesCaseBlindAndInWindowsOrder()
    {
        using var container = new TestContainer();
        string directory = Path.Combine(container.Home, "data");
        container.Write(Path.Combine(directory, "sc2600.bin"));
        container.Write(Path.Combine(directory, "SC2601.BIN"));
        container.Write(Path.Combine(directory, "notes.txt"));

        var resolver = new AnyCaseNameResolver(namesMatchExactly: true);
        string[] binFiles = resolver.Enumerate(directory, "*.BIN").ToArray();

        Assert.Equal(2, binFiles.Length);
        Assert.Equal("sc2600.bin", Path.GetFileName(binFiles[0]));
        Assert.Equal("SC2601.BIN", Path.GetFileName(binFiles[1]));
        Assert.Empty(resolver.Enumerate(Path.Combine(container.Home, "missing"), "*.BIN"));
    }
}

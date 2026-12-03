namespace Ome.Platform.Ios.Tests;

public sealed class SandboxLayoutTests
{
    [Fact]
    public void Layout_PlacesEveryFolderInTheiOSContainer()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        Assert.Equal(
            Path.Combine(container.Home, "Library", "Application Support", IosSandboxLayout.AppFolderName),
            layout.Root);
        Assert.Equal(Path.Combine(container.Home, "Library", "Caches", IosSandboxLayout.AppFolderName),
                     layout.CacheRoot);
        Assert.Equal(Path.Combine(container.Temporary, IosSandboxLayout.AppFolderName), layout.TempRoot);

        // The imported games live where the shell imports them and the Files app shows them (W223: the engine used to look
        // under Application Support while the shell listed the game under Documents).
        Assert.Equal(Path.Combine(layout.DocumentsRoot, "Games"), layout.Folder(SandboxFolder.Games));

        // Backed up, app-private: the folders a support report and the engine's own state live in.
        foreach (SandboxFolder folder in new[]
                 { SandboxFolder.Profiles, SandboxFolder.Saves, SandboxFolder.Logs })
            Assert.True(SandboxPathPolicy.IsWithin(layout.Folder(folder), layout.Root), folder.ToString());

        // Lifetime owned by the system, not by the layout root.
        Assert.True(SandboxPathPolicy.IsWithin(layout.Folder(SandboxFolder.Cache), layout.CacheRoot));
        Assert.True(SandboxPathPolicy.IsWithin(layout.Folder(SandboxFolder.Temp), layout.TempRoot));

        Assert.True(layout.IsWellFormed(out string reason), reason);
    }

    [Fact]
    public void Layout_CreatesEveryFolderOnce()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        IReadOnlyList<string> created = layout.CreateAll();
        Assert.Equal(Enum.GetValues<SandboxFolder>().Length, created.Count);
        foreach (SandboxFolder folder in Enum.GetValues<SandboxFolder>())
            Assert.True(Directory.Exists(layout.Folder(folder)), folder.ToString());

        // A second launch creates nothing and still reports every folder.
        Assert.Empty(layout.CreateAll());
        foreach (SandboxFolder folder in Enum.GetValues<SandboxFolder>())
            Assert.True(Directory.Exists(layout.Folder(folder)), folder.ToString());
    }

    [Fact]
    public void Layout_GameAndProfilePathsAreSeparatePerGame()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        Assert.Equal(Path.Combine(layout.Folder(SandboxFolder.Games), "koukaku"), layout.GamePath("koukaku"));
        Assert.Equal(Path.Combine(layout.Folder(SandboxFolder.Profiles), "koukaku"), layout.ProfilePath("koukaku"));
        Assert.NotEqual(layout.GamePath("koukaku"), layout.GamePath("arterial"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("")]
    public void Layout_RefusesAGameIdThatIsNotASingleSegment(string gameId)
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        Assert.ThrowsAny<ArgumentException>(() => layout.GamePath(gameId));
        Assert.ThrowsAny<ArgumentException>(() => layout.ProfilePath(gameId));
    }

    [Fact]
    public void Layout_ClearTempLeavesTheFolderInPlace()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;
        layout.CreateAll();
        container.Write(Path.Combine(layout.Folder(SandboxFolder.Temp), "stale", "part.alf"));
        container.Write(Path.Combine(layout.Folder(SandboxFolder.Temp), "one.tmp"));

        Assert.Equal(2, layout.ClearTemp());
        Assert.True(Directory.Exists(layout.Folder(SandboxFolder.Temp)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(layout.Folder(SandboxFolder.Temp)));
        Assert.Equal(0, layout.ClearTemp());
    }

    [Fact]
    public void Layout_DescribeNamesEveryFolder()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        string description = layout.Describe();
        Assert.Contains(layout.Root, description, StringComparison.Ordinal);
        foreach (SandboxFolder folder in Enum.GetValues<SandboxFolder>())
            Assert.Contains($"{folder}: {layout.Folder(folder)}", description, StringComparison.Ordinal);
    }

    [Fact]
    public void Environment_RefusesARelativeContainer()
    {
        // An iOS app has no meaningful current directory, so a relative container is refused rather than resolved.
        Assert.Throws<ArgumentException>(() => new PlatformEnvironment("relative/home", Path.GetTempPath()));
    }

    [Fact]
    public void Environment_RefusesAnEmptyBundleDirectoryInsteadOfUsingIt()
    {
        // The spike of 2026-12-02 hit this shape from the other side: Godot answered'' for res:// on iOS, and the bundle
        // probes then numbered files in the current directory. The platform layer refuses the empty answer, so no path
        // in the engine can be built from it by accident.
        Assert.ThrowsAny<ArgumentException>(() => new PlatformEnvironment(
            Path.GetTempPath(), Path.GetTempPath(), bundleDirectory: ""));
        Assert.ThrowsAny<ArgumentException>(() => new PlatformEnvironment(
            Path.GetTempPath(), Path.GetTempPath(), bundleDirectory: "   "));
    }

    [Fact]
    public void Environment_KeepsAnAbsoluteBundleDirectoryAsTheHostNamedIt()
    {
        string bundle = Path.Combine(Path.GetTempPath(), "OpenMaidSpike.app");
        var environment = new PlatformEnvironment(Path.GetTempPath(), Path.GetTempPath(), bundle);

        Assert.Equal(SandboxPathPolicy.Normalize(bundle), environment.BundleDirectory);
    }
}

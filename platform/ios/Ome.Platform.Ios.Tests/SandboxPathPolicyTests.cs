namespace Ome.Platform.Ios.Tests;

public sealed class SandboxPathPolicyTests
{
    [Fact]
    public void IsWithin_AcceptsTheRootItselfAndItsChildren()
    {
        string root = Path.Combine(Path.GetTempPath(), "ome-policy", "root");
        Assert.True(SandboxPathPolicy.IsWithin(root, root));
        Assert.True(SandboxPathPolicy.IsWithin(Path.Combine(root, "Games", "koukaku"), root));
        // A trailing separator is the same folder.
        Assert.True(SandboxPathPolicy.IsWithin(root + Path.DirectorySeparatorChar, root));
    }

    [Fact]
    public void IsWithin_RefusesAParentAndASiblingWithTheRootsPrefix()
    {
        string root = Path.Combine(Path.GetTempPath(), "ome-policy", "root");
        Assert.False(SandboxPathPolicy.IsWithin(Path.GetDirectoryName(root)!, root));
        // "root2" begins with "root" as text but is not below it: the check compares segments, not a prefix.
        Assert.False(SandboxPathPolicy.IsWithin(root + "2", root));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("games/../../escape.txt")]
    [InlineData("..\\escape.txt")]
    public void ResolveWithin_RefusesANameThatLeavesTheFolder(string relative)
    {
        string root = Path.Combine(Path.GetTempPath(), "ome-policy", "root");
        var error = Assert.Throws<PathTraversalException>(
            () => SandboxPathPolicy.ResolveWithin(root, relative, "import entry"));
        Assert.Equal(relative, error.Relative);
        Assert.Equal(root, error.Root);
    }

    [Fact]
    public void ResolveWithin_RefusesAnAbsoluteName()
    {
        string root = Path.Combine(Path.GetTempPath(), "ome-policy", "root");
        string absolute = Path.Combine(Path.GetTempPath(), "elsewhere", "file.alf");
        Assert.Throws<PathTraversalException>(
            () => SandboxPathPolicy.ResolveWithin(root, absolute, "import entry"));
    }

    [Fact]
    public void ResolveWithin_AcceptsANestedRelativeName()
    {
        string root = Path.Combine(Path.GetTempPath(), "ome-policy", "root");
        Assert.Equal(
            Path.Combine(root, "data", "SAVE.DAT"),
            SandboxPathPolicy.ResolveWithin(root, Path.Combine("data", "SAVE.DAT"), "import entry"));
    }

    [Theory]
    [InlineData(@"C:\Games\koukaku", true)]
    [InlineData(@"C:Games", true)]
    [InlineData(@"Games\koukaku", true)]
    [InlineData("Games/koukaku", false)]
    [InlineData("/var/mobile/games", false)]
    public void LooksLikeWindowsPath_RecognisesADesktopAssumption(string path, bool expected)
        => Assert.Equal(expected, SandboxPathPolicy.LooksLikeWindowsPath(path).IsWindowsPath);

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void RequireSegment_RefusesAPathWhereANameIsWanted(string name)
        => Assert.ThrowsAny<ArgumentException>(() => SandboxPathPolicy.RequireSegment(name, "gameId"));

    [Fact]
    public void RequireSegment_AcceptsAnOrdinaryName()
        => Assert.Equal("koukaku", SandboxPathPolicy.RequireSegment("koukaku", "gameId"));

    [Fact]
    public void SamePath_MatchesCaseExactlyAsTheContainerDoes()
    {
        string upper = Path.Combine(Path.GetTempPath(), "ome-policy", "OpenMaid");
        string lower = Path.Combine(Path.GetTempPath(), "ome-policy", "openmaid");
        Assert.True(SandboxPathPolicy.SamePath(upper, upper + Path.DirectorySeparatorChar));
        // iOS's container is case-sensitive, so these are two different folders.
        Assert.False(SandboxPathPolicy.SamePath(upper, lower));
    }
}

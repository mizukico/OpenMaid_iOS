namespace Ome.Engine.Ios.Tests;

/// <summary>
/// Blocker 1, the behaviour half: <see cref="OwnLibrary"/> must answer null on an Apple mobile platform without entering
/// the <c>libdl.so.2</c> path. On this host that P/Invoke would throw, so a null answer is the proof that it did not run —
/// the same failure the device would have seen at the first movie or voice clip.
/// </summary>
public class OwnLibraryTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void AnAppleMobileBuildNeverReachesTheDladdrLookup(bool dynamicCodeSupported, bool isWindows,
                                                              bool isAppleMobile)
        => Assert.Null(OwnLibrary.Locate(dynamicCodeSupported, isWindows, isAppleMobile));

    [Fact]
    public void UnderTheJitThereIsNoLibraryToName()
        => Assert.Null(OwnLibrary.Locate(dynamicCodeSupported: true, isWindows: false, isAppleMobile: false));

    [Fact]
    public void TheDirectoryIsNullOnAJustInTimeHost()
    {
        // This test process runs with a JIT, exactly like a development run of the engine.
        Assert.True(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported);
        Assert.Null(OwnLibrary.Directory);
    }

    [Fact]
    public void TheWindowsAndLinuxLookupsAreStillDeclared()
    {
        // The patch removes the iOS dependency by choosing a different branch, not by deleting the desktop ones.
        string source = File.ReadAllText(Path.Combine(
            RepositoryPaths.Upstream, "engine", "Ome.Engine.Frontend", "OwnLibrary.cs"));
        Assert.Contains("GetModuleHandleExW", source);
        Assert.Contains("libdl.so.2", source);
        Assert.Contains("NativeImageLocation.Choose", source);
    }
}

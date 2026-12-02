namespace SpikeCore.Tests;

/// <summary>
/// The device run of 2026-12-02 reported <c>appDir=</c> with nothing after it, because an exported iOS build answers an
/// empty string for <c>GlobalizePath("res://")</c>. Two bundle probes then threw or wrote to the working directory. These
/// tests pin the replacement rule: the directory comes from the executable, and a directory that cannot be derived is an
/// explicit, readable failure rather than an empty string that looks like an answer.
/// </summary>
public sealed class AppLocationTests
{
    private const string LiveContainerExecutable =
        "/private/var/mobile/Containers/Data/Application/E9BB/Documents/Applications/org.openmaid.spike.app/OpenMaidSpike";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoExecutablePathIsAnExplicitProblem(string? executablePath)
    {
        var location = AppLocation.Resolve(executablePath, engineReportedResDirectory: "");

        Assert.False(location.Resolved);
        Assert.Equal("", location.Directory);
        Assert.Contains("no executable path", location.Problem);
        Assert.StartsWith("UNRESOLVED:", location.Describe());
        Assert.Throws<InvalidOperationException>(() => location.Require());
    }

    [Theory]
    [InlineData("OpenMaidSpike")]   // the bare file name the runtime reported in the bad report
    [InlineData("/OpenMaidSpike")]  // the root is not an app directory
    [InlineData("C:")]              // a drive letter alone is not one either
    public void APathWithoutADirectoryIsAnExplicitProblem(string executablePath)
    {
        var location = AppLocation.Resolve(executablePath, "");

        Assert.False(location.Resolved);
        Assert.Contains("names no directory", location.Problem);
    }

    [Fact]
    public void TheLiveContainerExecutableYieldsTheAppBundle()
    {
        // The measured shape: the executable sits inside the unpacked .app, and res:// answered '' on the device.
        var location = AppLocation.Resolve(LiveContainerExecutable, engineReportedResDirectory: "");

        Assert.True(location.Resolved);
        Assert.Equal(
            "/private/var/mobile/Containers/Data/Application/E9BB/Documents/Applications/org.openmaid.spike.app",
            location.Directory);
        Assert.True(location.IsAppBundle);
        Assert.Null(location.Problem);
        Assert.Equal("", location.EngineReportedResDirectory);
        Assert.Contains("engine res:// answered ''", location.Describe());
        Assert.Equal(location.Directory, location.Require());
    }

    [Fact]
    public void AWindowsExecutablePathKeepsItsOwnSeparators()
    {
        // A development host resolves the same way; the derivation must not depend on the host's separator.
        var location = AppLocation.Resolve(@"C:\OpenMaid\spike\bin\OpenMaidSpike.exe", engineReportedResDirectory: null);

        Assert.True(location.Resolved);
        Assert.Equal("C:/OpenMaid/spike/bin", location.Directory);
        Assert.False(location.IsAppBundle);
    }

    [Fact]
    public void ATrailingSeparatorDoesNotBecomeTheFileName()
    {
        var location = AppLocation.Resolve("/apps/OpenMaidSpike.app/", "");

        Assert.True(location.Resolved);
        Assert.Equal("/apps", location.Directory);
    }

    [Fact]
    public void TheEnginesAnswerIsRecordedButNeverUsed()
    {
        // res:// points at the pack's virtual root; even when it does globalise to something, the executable decides.
        var location = AppLocation.Resolve("/apps/Game.app/Game", "/somewhere/else");

        Assert.Equal("/apps/Game.app", location.Directory);
        Assert.Equal("/somewhere/else", location.EngineReportedResDirectory);
    }

    [Fact]
    public void AnUnresolvedLocationCanBeHandedToACallerThatNeverResolvedOne()
    {
        var location = AppLocation.Unresolved("not resolved yet");

        Assert.False(location.Resolved);
        Assert.Contains("not resolved yet", location.Problem);
        Assert.ThrowsAny<ArgumentException>(() => AppLocation.Unresolved(" "));
    }
}

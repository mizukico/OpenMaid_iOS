namespace Ome.Platform.Ios.Tests;

public sealed class IosLaunchPlanTests
{
    [Fact]
    public void Arguments_HandTheEngineBothRootsFromTheSandbox()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        IReadOnlyList<string> arguments = IosLaunchPlan.Arguments(layout, "koukaku");

        Assert.Equal(
            [
                IosLaunchPlan.GameRootOption, layout.GamePath("koukaku"),
                IosLaunchPlan.DataRootOption, layout.ProfilePath("koukaku"),
            ],
            arguments);
        // Nothing in the list depends on a working directory or an executable's folder.
        foreach (string value in arguments.Where(value => !value.StartsWith("--", StringComparison.Ordinal)))
            Assert.True(Path.IsPathRooted(value), value);
    }

    [Fact]
    public void Arguments_AndOptionNamesMatchTheEnginesOwn()
    {
        // The values the engine reads (GameRootSelection.OptionName, RunResolver.DataRootOption, InstallFileNames).
        // Spelled out here so a change upstream fails a test instead of a device run.
        Assert.Equal("--game-root", IosLaunchPlan.GameRootOption);
        Assert.Equal("--data-root", IosLaunchPlan.DataRootOption);
        Assert.Equal("SYS4INI.BIN", IosLaunchPlan.CatalogName);
    }

    [Fact]
    public void IOSStartsNoChildProcess()
    {
        // The desktop build hands over to the launcher through OS.CreateProcess; iOS has neither.
        Assert.False(IosLaunchPlan.SupportsLauncherHandover);
    }

    [Fact]
    public void RequireGameRoot_ReturnsTheFolderWhoseCatalogIsThereUnderAnyCase()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;
        container.Write(Path.Combine(layout.GamePath("koukaku"), "sys4ini.bin"), "catalog");

        Assert.Equal(layout.GamePath("koukaku"), IosLaunchPlan.RequireGameRoot(layout, "koukaku"));
    }

    [Fact]
    public void RequireGameRoot_NamesWhatIsMissingWhenTheGameIsNotInstalled()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;

        var error = Assert.Throws<GameNotInstalledException>(
            () => IosLaunchPlan.RequireGameRoot(layout, "koukaku"));
        Assert.Equal("koukaku", error.GameId);
        Assert.Equal(layout.GamePath("koukaku"), error.Root);
        Assert.Contains("SYS4INI.BIN", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Arguments_RefuseAGameIdThatWouldLeaveTheSandbox()
    {
        using var container = new TestContainer();
        IosSandboxLayout layout = container.Layout;
        Assert.ThrowsAny<ArgumentException>(() => IosLaunchPlan.Arguments(layout, "../koukaku"));
    }
}

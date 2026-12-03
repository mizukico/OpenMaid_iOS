namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The boot → library → launch flow (#W93): an empty root shows the import guidance, any entry shows the list, and a
/// launch attempt always surfaces its outcome — started, failed with the reason, or "no engine in this build". The
/// engine is behind <see cref="IEngineLauncher"/>, so every branch is exercised here with fakes, not the runtime.
/// </summary>
public sealed class GameLibraryFlowTests
{
    private static GameLibraryEntry Usable(string id) =>
        new(id, Path.Combine(Path.GetTempPath(), id), true, GameDataFingerprint.Empty, [], string.Empty);

    private static GameLibraryEntry Unusable(string id, string message, params string[] failed) =>
        new(id, Path.Combine(Path.GetTempPath(), id), false, GameDataFingerprint.Empty, failed, message);

    [Fact]
    public void EmptyRootShowsTheImportGuidance()
    {
        string documents = Path.Combine(Path.GetTempPath(), "ome-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(documents);
        try
        {
            LibraryScreenModel screen = GameLibraryFlow.Scan(documents);

            Assert.Equal(LibraryScreenState.Guidance, screen.State);
            Assert.Empty(screen.Entries);
            Assert.False(screen.HasUsable);
            // The guidance names the Games folder, not a fixed game folder name: the player chooses the folder name.
            Assert.Contains("Games", screen.Guidance);
            Assert.DoesNotContain("arterial", screen.Guidance, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("SYSTEM4.BIN", screen.Guidance);
            Assert.Contains("SYS4438", screen.Guidance);
            Assert.Contains("SYS4443", screen.Guidance);
            Assert.Contains("名字随意", screen.Guidance);
            Assert.Contains("整包", screen.Guidance);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    [Fact]
    public void ExistingDirectoriesShowTheLibrary()
    {
        IReadOnlyList<GameLibraryEntry> entries = [Usable("arterial"), Unusable("broken", "缺 SYS4INI.BIN", "index.sys4ini.present")];

        LibraryScreenModel screen = GameLibraryFlow.Scan(Path.GetTempPath(), entries);

        Assert.Equal(LibraryScreenState.Library, screen.State);
        Assert.Equal(2, screen.Entries.Count);
        Assert.True(screen.HasUsable);
        Assert.Equal(string.Empty, screen.Guidance);
    }

    [Fact]
    public void LaunchFailureIsSurfacedWithReasonAndDetail()
    {
        var launcher = new FakeLauncher(EngineLaunchResult.Failed("引擎初始化失败：脚本表缺失", "InvalidOperationException"));

        EngineLaunchResult result = GameLibraryFlow.Launch(Usable("arterial"), launcher);

        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Contains("引擎初始化失败", result.Message);
        Assert.Equal("InvalidOperationException", result.Detail);
    }

    [Fact]
    public void UnusableEntryKeepsItsSpecificMissingText()
    {
        GameLibraryEntry entry = Unusable("broken", "缺 SYS4INI.BIN（资源索引）：只有 ALF 没有索引，游戏无法定位任何资源。",
            "index.sys4ini.present");

        EngineLaunchResult result = GameLibraryFlow.Launch(entry, new FakeLauncher(EngineLaunchResult.Started("never reached")));

        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Contains("不可用", result.Message);
        Assert.Contains("缺 SYS4INI.BIN（资源索引）", result.Message);
        Assert.Equal("index.sys4ini.present", result.Detail);
    }

    [Fact]
    public void MissingEngineEntryPointSaysNotAvailable()
    {
        EngineLaunchResult result = GameLibraryFlow.Launch(Usable("arterial"), launcher: null);

        Assert.Equal(EngineLaunchStatus.NotAvailable, result.Status);
        Assert.Contains("引擎未接入", result.Message);
    }

    [Fact]
    public void ThrowingEngineEntryPointBecomesAFailureNotACrash()
    {
        EngineLaunchResult result = GameLibraryFlow.Launch(Usable("arterial"), new ThrowingLauncher());

        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Contains("引擎启动失败", result.Message);
        Assert.Contains("boom", result.Message);
        Assert.Equal("InvalidOperationException", result.Detail);
    }

    [Fact]
    public void NothingSelectedIsAFailure()
    {
        EngineLaunchResult result = GameLibraryFlow.Launch(entry: null, new FakeLauncher(EngineLaunchResult.Started("x")));

        Assert.Equal(EngineLaunchStatus.Failed, result.Status);
        Assert.Contains("没有选中", result.Message);
    }

    private sealed class FakeLauncher(EngineLaunchResult outcome) : IEngineLauncher
    {
        public EngineLaunchResult Launch(string gameRoot) => outcome;
    }

    private sealed class ThrowingLauncher : IEngineLauncher
    {
        public EngineLaunchResult Launch(string gameRoot) => throw new InvalidOperationException("boom");
    }
}
